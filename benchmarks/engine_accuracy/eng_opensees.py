"""OpenSees (OpenSeesPy) adapter.

Frames: elasticBeamColumn (Euler-Bernoulli, with end releases) or ElasticTimoshenkoBeam when the
section has shear areas. ElasticTimoshenkoBeam silently ignores the PDelta and Corotational
transformations (it returns the first-order answer), so second-order runs use a forceBeamColumn with
an elastic section plus shear springs (section Aggregator, Vy and Vz) instead; timo="elastic" keeps
the trap for the comparison. Trusses: `truss` with an Elastic material. Second order: geomTransf PDelta
(P-delta) or Corotational (large displacement), solved with Newton iterations. Shells: ShellMITC4
(thick, Mindlin) or ShellDKGQ (thin, Kirchhoff) with an elastic membrane-plate section; OpenSees has
no surface load on these shells, so pressure goes on as tributary nodal loads (area / 4 per corner).

OpenSees' local axes are given by a vector in the local x-z plane (vecxz); the neutral model's local
z is used for it, so local y and z, and Iy and Iz, mean the same as everywhere else in the harness.
"""
import time
import numpy as np
import openseespy.opensees as ops
from model import local_axes, truss_only_nodes
from reference import equivalent_nodal

REL_CODE = {(False, False): 0, (True, False): 1, (False, True): 2, (True, True): 3}
SHELL = "ShellMITC4"


def _ghost_id(model):
    return max(model["nodes"]) + 1


def build(model, transf="Linear", shell=None, mass=False, udl_mode="element", timo=None):
    timo = timo or ("elastic" if transf == "Linear" else "force")
    shell = shell or SHELL
    ops.wipe()
    ops.model("basic", "-ndm", 3, "-ndf", 6)
    for n, p in model["nodes"].items():
        ops.node(int(n), *map(float, p))
    restrained = {n: list(r) for n, r in model["supports"].items()}
    for n in truss_only_nodes(model):
        r = restrained.setdefault(n, [False] * 6)
        r[3] = r[4] = r[5] = True
    for n, r in restrained.items():
        if any(r):
            ops.fix(int(n), *[1 if x else 0 for x in r])
    # springs: zeroLength to a fixed ghost node at the same place
    gid = _ghost_id(model)
    mat_id = 1000
    ele_id = 0
    for n, kk in model["springs"].items():
        p = model["nodes"][n]
        ops.node(gid, *map(float, p)); ops.fix(gid, 1, 1, 1, 1, 1, 1)
        mats, dirs = [], []
        for d in range(6):
            if kk[d]:
                mat_id += 1
                ops.uniaxialMaterial("Elastic", mat_id, float(kk[d]))
                mats.append(mat_id); dirs.append(d + 1)
        ele_id += 1
        ops.element("zeroLength", 900000 + ele_id, gid, int(n), "-mat", *mats, "-dir", *dirs)
        gid += 1
    # truss material per model material
    truss_mat = {}
    for k, m in model["materials"].items():
        mat_id += 1
        ops.uniaxialMaterial("Elastic", mat_id, float(m["E"]))
        truss_mat[k] = mat_id
    tid = 0
    nodal = [(n, np.array(f, float)) for n, f in model["nodal"]]
    eload = []
    for mid, m in model["members"].items():
        mat = model["materials"][m["mat"]]
        s = model["sections"][m["sec"]]
        E = mat["E"]; G = E / (2 * (1 + mat["nu"]))
        rho_l = mat.get("rho", 0.0) * s["A"] if mass else 0.0
        if m.get("type", "frame") == "truss":
            args = ["truss", int(mid), m["i"], m["j"], float(s["A"]), truss_mat[m["mat"]]]
            if rho_l:
                args += ["-rho", rho_l, "-cMass", 1]
            ops.element(*args)
            continue
        R, L = local_axes(model, mid)
        tid += 1
        ops.geomTransf(transf, tid, *map(float, R[2]))
        rel = set(m.get("rel", ()))
        if "Avy" in s or "Avz" in s:
            if rel:
                raise NotImplementedError("releases on a Timoshenko member")
            if timo == "force":
                mat_id += 2; sid = 10000 + int(mid) * 2
                ops.section("Elastic", sid, E, s["A"], s["Iz"], s["Iy"], G, s["J"])
                ops.uniaxialMaterial("Elastic", mat_id - 1, G * s.get("Avy", 1e10))
                ops.uniaxialMaterial("Elastic", mat_id, G * s.get("Avz", 1e10))
                ops.section("Aggregator", sid + 1, mat_id - 1, "Vy", mat_id, "Vz", "-section", sid)
                ops.beamIntegration("Lobatto", sid + 1, sid + 1, 5)
                args = ["forceBeamColumn", int(mid), m["i"], m["j"], tid, sid + 1]
                if rho_l:
                    args += ["-mass", rho_l]
                ops.element(*args)
                continue
            args = ["ElasticTimoshenkoBeam", int(mid), m["i"], m["j"], E, G, s["A"], s["J"], s["Iy"], s["Iz"],
                    s.get("Avy", 1e10), s.get("Avz", 1e10), tid]
            if rho_l:
                args += ["-mass", rho_l, "-cMass"]
        else:
            args = ["elasticBeamColumn", int(mid), m["i"], m["j"], s["A"], E, G, s["J"], s["Iy"], s["Iz"], tid]
            if rho_l:
                args += ["-mass", rho_l, "-cMass"]
            rz = REL_CODE[("mzi" in rel, "mzj" in rel)]
            ry = REL_CODE[("myi" in rel, "myj" in rel)]
            if rz:
                args += ["-releasez", rz]
            if ry:
                args += ["-releasey", ry]
        ops.element(*args)
    for mid, q in model["udl"]:
        m = model["members"][mid]
        if udl_mode == "element" and m.get("type", "frame") == "frame":
            R, _ = local_axes(model, mid)
            ql = R @ np.asarray(q, float)
            eload.append((mid, ql))
        else:
            fg = equivalent_nodal(model, mid, q)
            nodal.append((m["i"], fg[:6])); nodal.append((m["j"], fg[6:]))
    # shells
    if model["quads"]:
        sec_id = 0
        secs = {}
        for qid, qd in model["quads"].items():
            key = (qd["mat"], qd["t"])
            if key not in secs:
                sec_id += 1
                mt = model["materials"][qd["mat"]]
                ops.section("ElasticMembranePlateSection", 5000 + sec_id, float(mt["E"]), float(mt["nu"]), float(qd["t"]),
                            float(mt.get("rho", 0.0)) if mass else 0.0)
                secs[key] = 5000 + sec_id
            ops.element(shell, 2000000 + int(qid), *[int(x) for x in qd["nodes"]], secs[key])
        for qid, p in model["pressure"]:
            pts = np.array([model["nodes"][x] for x in model["quads"][qid]["nodes"]], float)
            nrm = np.cross(pts[2] - pts[0], pts[3] - pts[1])
            area = 0.5 * np.linalg.norm(nrm)
            nrm /= np.linalg.norm(nrm)
            if nrm[2] < 0:
                nrm = -nrm
            f = -p * area / 4.0 * nrm
            for x in model["quads"][qid]["nodes"]:
                nodal.append((x, np.r_[f, 0, 0, 0]))
    if mass:
        for n, mm in model["masses"].items():
            ops.mass(int(n), mm, mm, mm, 0.0, 0.0, 0.0)
    ops.timeSeries("Linear", 1)
    ops.pattern("Plain", 1, 1)
    tot = {}
    for n, f in nodal:
        tot[n] = tot.get(n, np.zeros(6)) + f
    for n, f in tot.items():
        ops.load(int(n), *map(float, f))
    for mid, ql in eload:
        ops.eleLoad("-ele", int(mid), "-type", "-beamUniform", float(ql[1]), float(ql[2]), float(ql[0]))


def _analysis(n_steps=1, newton=False, tol=1e-12):
    ops.constraints("Transformation")
    ops.numberer("RCM")
    ops.system("UmfPack")
    ops.test("NormDispIncr", tol, 100)
    ops.algorithm("Newton" if newton else "Linear")
    ops.integrator("LoadControl", 1.0 / n_steps)
    ops.analysis("Static")
    ok = ops.analyze(n_steps)
    if ok != 0:
        raise RuntimeError(f"OpenSees analysis did not converge (code {ok})")


def parse(model):
    ops.reactions()
    disp, reac = {}, {}
    for n in model["nodes"]:
        disp[n] = np.array(ops.nodeDisp(int(n)), float)
        if n in model["supports"] or n in model["springs"]:
            r = np.array(ops.nodeReaction(int(n)), float)
            if n in model["springs"]:
                # the spring force sits in the zeroLength element, not in the node's reaction
                kk = np.array(model["springs"][n], float)
                r = r - kk * disp[n]
            reac[n] = r
    return {"disp": disp, "reac": reac}


def linear(model, shell=None, udl_mode="element"):
    t = time.perf_counter()
    build(model, shell=shell, udl_mode=udl_mode)
    _analysis()
    out = parse(model)
    out["time"] = time.perf_counter() - t
    return out


def pdelta(model, timo=None):
    build(model, transf="PDelta", timo=timo)
    _analysis(n_steps=1, newton=True)
    return parse(model)


def corotational(model, n_steps=10):
    build(model, transf="Corotational")
    _analysis(n_steps=n_steps, newton=True)
    return parse(model)


def modal(model, n=6, solver="-genBandArpack"):
    """Arpack first. It refuses a request for as many modes as the model has mass-carrying dofs, so on
    failure the full LAPACK solver is used and its zero (massless-dof) roots are dropped."""
    build(model, mass=True)
    try:
        lam = list(ops.eigen(solver, n))
    except Exception:
        lam = []
    if len(lam) < n:
        build(model, mass=True)
        lam = []
        for k in range(n, 0, -1):
            try:
                lam = list(ops.eigen("-fullGenLapack", k))
                break
            except Exception:
                continue
    lam = np.array([x for x in lam if np.isfinite(x) and x > 1e-9], float)
    return sorted(np.sqrt(lam) / (2 * np.pi))[:n]


def _tangent():
    """Tangent stiffness on the free equations (FullGeneral system, so printA can return it)."""
    n = ops.systemSize()
    A = np.array(ops.printA("-ret"), float).reshape(n, n)
    return A


def buckling(model, n=3, eps=1e-3):
    """OpenSees has no linear buckling command. As with Kratos, the geometric stiffness is taken from
    the PDelta transformation's own tangent: Kg = (K(eps * load) - K(0)) / eps, then K0 v = -lambda Kg v."""
    import scipy.linalg as sl
    build(model, transf="PDelta")
    ops.constraints("Transformation"); ops.numberer("Plain"); ops.system("FullGeneral")
    ops.test("NormDispIncr", 1e-12, 50); ops.algorithm("Newton")
    ops.integrator("LoadControl", 0.0); ops.analysis("Static")
    ops.analyze(1)
    K0 = _tangent()
    ops.integrator("LoadControl", eps)
    ops.analyze(1)
    K1 = _tangent()
    Kg = (K1 - K0) / eps
    w = sl.eigvals(K0, -Kg)
    w = np.real(w[np.isfinite(w)])
    w = np.sort(w[w > 1e-9])
    return list(w[:n])
