"""PyNite (PyNiteFEA) adapter.

PyNite treats global Y as up, so the neutral model (Z up) is turned -90 deg about X:
(x, y, z) -> (x, z, -y). Vectors (forces, moments, displacements) turn the same way.
"""
import math, time
import numpy as np
from Pynite import FEModel3D
from model import local_axes, truss_only_nodes

Rm = np.array([[1, 0, 0], [0, 0, 1], [0, -1, 0]], float)   # neutral -> PyNite


def to_p(v):
    return Rm @ np.asarray(v, float)


def from_p(v):
    return Rm.T @ np.asarray(v, float)


def _align_member(fm, name, want_y):
    """Set PyNite's member.rotation so its local y equals want_y (PyNite frame)."""
    mem = fm.members[name]
    mem.rotation = 0.0
    sub = mem
    T0 = _T(mem)
    x, y0 = T0[0], T0[1]
    th = math.degrees(math.atan2(np.dot(np.cross(y0, want_y), x), np.dot(y0, want_y)))
    for cand in (th, -th):
        mem.rotation = cand
        if np.allclose(_T(mem)[1], want_y, atol=1e-8):
            return
    raise RuntimeError(f"cannot align local axes of member {name}")


def _T(mem):
    # PhysMember builds sub-members lazily; Member3D.T works on the physical member too.
    return np.asarray(mem.T())[0:3, 0:3]


def build(model, mass_case=False):
    fm = FEModel3D()
    for n, p in model["nodes"].items():
        q = to_p(p)
        fm.add_node(str(n), *q)
    for k, m in model["materials"].items():
        G = m["E"] / (2 * (1 + m["nu"]))
        fm.add_material(str(k), m["E"], G, m["nu"], m.get("rho", 0.0))
    for k, s in model["sections"].items():
        fm.add_section(str(k), s["A"], s["Iy"], s["Iz"], s["J"])
    for mid, m in model["members"].items():
        name = str(mid)
        fm.add_member(name, str(m["i"]), str(m["j"]), str(m["mat"]), str(m["sec"]))
        R, L = local_axes(model, mid)
        _align_member(fm, name, to_p(R[1]))
        rel = set(m.get("rel", ()))
        if m.get("type", "frame") == "truss":
            # a truss carries no torsion either: release twist at one end too, or PyNite keeps a torsion spring
            fm.def_releases(name, Rxi=True, Ryi=True, Rzi=True, Ryj=True, Rzj=True)
        elif rel:
            fm.def_releases(name, Ryi="myi" in rel, Rzi="mzi" in rel, Ryj="myj" in rel, Rzj="mzj" in rel)
    for q in model["quads"].values():
        pass
    for qid, q in model["quads"].items():
        a, b, c, d = (str(x) for x in q["nodes"])
        fm.add_quad(f"Q{qid}", a, b, c, d, q["t"], str(q["mat"]))
    restrained = {n: list(r) for n, r in model["supports"].items()}
    for n in truss_only_nodes(model):
        r = restrained.setdefault(n, [False] * 6)
        r[3] = r[4] = r[5] = True
    # neutral ux,uy,uz,rx,ry,rz -> PyNite DX=ux, DY=uz, DZ=uy (with sign), RX=rx, RY=rz, RZ=ry
    for n, r in restrained.items():
        fm.def_support(str(n), r[0], r[2], r[1], r[3], r[5], r[4])
    for n, kk in model["springs"].items():
        mp = {0: "DX", 2: "DY", 1: "DZ", 3: "RX", 5: "RY", 4: "RZ"}
        for d in range(6):
            if kk[d]:
                fm.def_support_spring(str(n), mp[d], kk[d])
    for n, f in model["nodal"]:
        F, M = to_p(f[:3]), to_p(f[3:])
        for v, name in zip(list(F) + list(M), ["FX", "FY", "FZ", "MX", "MY", "MZ"]):
            if abs(v) > 0:
                fm.add_node_load(str(n), name, float(v), case="Case 1")
    for mid, q in model["udl"]:
        Q = to_p(q)
        for v, name in zip(Q, ["FX", "FY", "FZ"]):
            if abs(v) > 0:
                fm.add_member_dist_load(str(mid), name, float(v), float(v), case="Case 1")
    for qid, p in model["pressure"]:
        fm.add_quad_surface_pressure(f"Q{qid}", -p, case="Case 1")  # PyNite: + along quad local z
    if mass_case:
        # PyNite builds mass only from loads in a "mass" load combination: member self-weight
        # (consistent mass, from rho) plus nodal loads divided by g (lumped translational mass).
        if any(m.get("rho", 0) > 0 for m in model["materials"].values()) and model["members"]:
            fm.add_member_self_weight("FY", -1.0, case="Mass")
        for n, m in model["masses"].items():
            fm.add_node_load(str(n), "FY", -m * 1.0, case="Mass")
        fm.add_load_combo("MassCombo", {"Mass": 1.0})
    fm.add_load_combo("Combo 1", {"Case 1": 1.0})
    return fm


def parse(fm, model, combo="Combo 1"):
    disp, reac = {}, {}
    for n in model["nodes"]:
        nd = fm.nodes[str(n)]
        u = from_p([nd.DX[combo], nd.DY[combo], nd.DZ[combo]])
        r = from_p([nd.RX[combo], nd.RY[combo], nd.RZ[combo]])
        disp[n] = np.r_[u, r]
        if n in model["supports"] or n in model["springs"]:
            F = from_p([nd.RxnFX[combo], nd.RxnFY[combo], nd.RxnFZ[combo]])
            M = from_p([nd.RxnMX[combo], nd.RxnMY[combo], nd.RxnMZ[combo]])
            reac[n] = np.r_[F, M]
    return {"disp": disp, "reac": reac}


def linear(model):
    t = time.perf_counter()
    fm = build(model)
    fm.analyze_linear(log=False, check_stability=False, check_statics=False)
    out = parse(fm, model)
    out["time"] = time.perf_counter() - t
    out["fm"] = fm
    return out


def pdelta(model):
    fm = build(model)
    fm.analyze_PDelta(log=False, check_stability=False)
    out = parse(fm, model)
    out["fm"] = fm
    return out


def modal(model, n=6):
    fm = build(model, mass_case=True)
    kw = dict(num_modes=n, log=False, check_stability=False, mass_combo_name="MassCombo", mass_direction="Y", gravity=1.0)
    fm.analyze_modal(**kw)
    freqs = list(fm.frequencies)
    return sorted(freqs)[:n], fm
