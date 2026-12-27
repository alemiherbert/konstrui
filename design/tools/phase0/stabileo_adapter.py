"""A Phase 0 adapter: runs a `konstrui.analysis` request on Stabileo (konstrui-engine) and
answers in `konstrui.analysis-result` form.

    python3 stabileo_adapter.py <request.json> <answer.json> [--engine path/to/konstrui-engine]

It shows the contract can be met by translating, with no change to the engine: members are
split at the requested stations, each load case is run with `linear3d`, and Konstrui's
combinations are added up here. The real adapter is C# in the add-in.
"""
from __future__ import annotations

import argparse
import json
import math
import os
import struct
import subprocess

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_ENGINE = os.path.normpath(os.path.join(HERE, "..", "..", "..", "target", "release",
                                               "konstrui-engine.exe" if os.name == "nt" else "konstrui-engine"))
DOFS = ("ux", "uy", "uz", "rx", "ry", "rz")


class Engine:
    def __init__(self, path):
        self.p = subprocess.Popen([path], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        self.n = 0

    def call(self, method, params=None):
        self.n += 1
        body = json.dumps({"v": 1, "id": self.n, "method": method, "params": params}).encode()
        self.p.stdin.write(struct.pack("<I", len(body)) + body)
        self.p.stdin.flush()
        size = struct.unpack("<I", self.p.stdout.read(4))[0]
        ans = json.loads(self.p.stdout.read(size))
        if not ans["ok"]:
            raise RuntimeError(f"{method}: {ans['error']['code']}: {ans['error']['message']}")
        return ans["result"]

    def close(self):
        try:
            self.call("shutdown")
        except Exception:
            pass
        self.p.wait(timeout=10)


def sub(a, b): return [a[i] - b[i] for i in range(3)]
def dot(a, b): return sum(a[i] * b[i] for i in range(3))
def scale(a, s): return [x * s for x in a]
def norm(a): return scale(a, 1 / math.sqrt(dot(a, a)))
def cross(a, b): return [a[1]*b[2] - a[2]*b[1], a[2]*b[0] - a[0]*b[2], a[0]*b[1] - a[1]*b[0]]


def local_axes(member, xyz_i, xyz_j):
    """Konstrui's member axes: x start to end; z up in the vertical plane through x
    (global X for a vertical member) unless the member gives local_z; y = z × x."""
    x = norm(sub(xyz_j, xyz_i))
    want = member.get("orientation", {}).get("local_z")
    if want is None:
        want = [1.0, 0.0, 0.0] if abs(x[2]) > 0.999 else [0.0, 0.0, 1.0]
    z = norm(sub(want, scale(x, dot(want, x))))
    y = cross(z, x)
    return x, y, z


class Unsupported(ValueError):
    """The request asks for something this adapter cannot do. It says so rather than leave it out,
    because a result that quietly ignores a spring, an offset or P-delta looks right and is not."""


def refuse(req):
    """Every part of the request this adapter does not carry into the engine, as a list of reasons."""
    out = []
    a = req["analysis"]
    if a.get("kind") != "linear":
        out.append(f"analysis kind {a.get('kind')!r} (this adapter runs linear only)")
    if "pdelta" in a or "modal" in a:
        out.append("pdelta or modal settings")
    m = req["model"]
    if m.get("shells"):
        out.append("shells")
    for mem in m["members"]:
        if mem.get("offsets"):
            out.append(f"offsets on member {mem['id']}")
        if "roll" in mem.get("orientation", {}):
            out.append(f"a roll angle on member {mem['id']}")
        for end in ("start", "end"):
            if mem.get("releases", {}).get(end, {}).get("N"):
                out.append(f"an axial release at the {end} of member {mem['id']}")
    for s in m["supports"]:
        if s.get("springs"):
            out.append(f"springs at node {s['node']}")
    for case in req["load_cases"]:
        if case.get("self_weight"):
            out.append(f"self weight in case {case['id']}")
        for ld in case["loads"]:
            if ld["type"] != "member_line" and ld["type"] != "node":
                out.append(f"a {ld['type']} load in case {case['id']}")
            elif ld["type"] == "member_line" and ({"from", "to"} & ld.keys() or ld.get("q_end", ld["q"]) != ld["q"]):
                out.append(f"a partial or varying line load on member {ld['member']} in case {case['id']}")
    known = {c["id"] for c in req["load_cases"]}
    for comb in a.get("combinations", []):
        for c in comb["factors"]:
            if c not in known:
                out.append(f"combination {comb['id']} names case {c!r}, which is not in the request")
    return out


def check_geometry(req):
    """Zero-length members and a local_z along the member make the axes undefined (a division by
    zero further on); say which member instead."""
    nodes = {n["id"]: n for n in req["model"]["nodes"]}
    for mem in req["model"]["members"]:
        a, b = nodes[mem["start"]], nodes[mem["end"]]
        pa, pb = [a["x"], a["y"], a["z"]], [b["x"], b["y"], b["z"]]
        if math.dist(pa, pb) < 1e-9:
            raise Unsupported(f"member {mem['id']} has zero length")
        want = mem.get("orientation", {}).get("local_z")
        if want is not None:
            x = norm(sub(pb, pa))
            if math.sqrt(dot(cross(want, x), cross(want, x))) < 1e-9 * max(1.0, math.sqrt(dot(want, want))):
                raise Unsupported(f"member {mem['id']}: local_z runs along the member")


def translate(req):
    """The request's model as Stabileo's SolverInput3D (without loads), plus what is needed to read results back."""
    m = req["model"]
    per = req["analysis"].get("stations", {}).get("per_member", 2)
    nodes, ids = {}, {}
    for k, n in enumerate(m["nodes"], 1):
        ids[n["id"]] = k
        nodes[str(k)] = {"id": k, "x": n["x"], "y": n["y"], "z": n["z"]}
    mats = {}
    mat_ids = {}
    for k, mt in enumerate(m["materials"], 1):
        mat_ids[mt["id"]] = k
        mats[str(k)] = {"id": k, "e": mt["E"], "nu": mt.get("nu", mt["E"] / (2 * mt["G"]) - 1)}
    secs, sec_ids = {}, {}
    for k, s in enumerate(m["sections"], 1):
        sec_ids[s["id"]] = k
        row = {"id": k, "name": s.get("name"), "a": s["A"], "iy": s["Iy"], "iz": s["Iz"], "j": s["J"]}
        if "Iw" in s: row["cw"] = s["Iw"]
        # Stabileo pairs asY with Iy (shear along local z) and asZ with Iz (shear along local y).
        if "Avz" in s: row["asY"] = s["Avz"]
        if "Avy" in s: row["asZ"] = s["Avy"]
        secs[str(k)] = row
    elements, layout = {}, {}
    next_node, next_el = len(nodes) + 1, 1
    for mem in m["members"]:
        a = m["nodes"][ids[mem["start"]] - 1]
        b = m["nodes"][ids[mem["end"]] - 1]
        pa, pb = [a["x"], a["y"], a["z"]], [b["x"], b["y"], b["z"]]
        x, y, z = local_axes(mem, pa, pb)
        length = math.dist(pa, pb)
        chain = [ids[mem["start"]]]
        for i in range(1, per - 1):
            t = i / (per - 1)
            p = [pa[d] + t * (pb[d] - pa[d]) for d in range(3)]
            nodes[str(next_node)] = {"id": next_node, "x": p[0], "y": p[1], "z": p[2]}
            chain.append(next_node)
            next_node += 1
        chain.append(ids[mem["end"]])
        rel = mem.get("releases", {})
        els = []
        for i in range(len(chain) - 1):
            e = {"id": next_el, "type": "frame", "nodeI": chain[i], "nodeJ": chain[i + 1],
                 "materialId": mat_ids[mem["material"]], "sectionId": sec_ids[mem["section"]],
                 "localYx": y[0], "localYy": y[1], "localYz": y[2]}
            if i == 0:
                s = rel.get("start", {})
                e.update(releaseTStart=s.get("T", False), releaseMyStart=s.get("My", False), releaseMzStart=s.get("Mz", False))
            if i == len(chain) - 2:
                s = rel.get("end", {})
                e.update(releaseTEnd=s.get("T", False), releaseMyEnd=s.get("My", False), releaseMzEnd=s.get("Mz", False))
            elements[str(next_el)] = e
            els.append(next_el)
            next_el += 1
        layout[mem["id"]] = {"elements": els, "nodes": chain, "length": length, "axes": (x, y, z)}
    supports = {}
    for k, s in enumerate(m["supports"], 1):
        row = {"nodeId": ids[s["node"]]}
        for dof, key in zip(DOFS, ("rx", "ry", "rz", "rrx", "rry", "rrz")):
            row[key] = dof in s["fix"]
        supports[str(k)] = row
    model = {"nodes": nodes, "materials": mats, "sections": secs, "elements": elements, "supports": supports, "loads": []}
    return model, ids, layout


def case_loads(case, ids, layout):
    out = []
    for ld in case["loads"]:
        if ld["type"] == "node":
            f, mm = ld.get("f", [0, 0, 0]), ld.get("m", [0, 0, 0])
            out.append({"type": "nodal", "data": {"nodeId": ids[ld["node"]], "fx": f[0], "fy": f[1], "fz": f[2],
                                                  "mx": mm[0], "my": mm[1], "mz": mm[2]}})
        elif ld["type"] == "member_line":
            lay = layout[ld["member"]]
            x, y, z = lay["axes"]
            g = {"global_x": [1, 0, 0], "global_y": [0, 1, 0], "global_z": [0, 0, 1],
                 "local_x": x, "local_y": y, "local_z": z}[ld["axis"]]
            q = ld["q"]
            qx, qy, qz = q * dot(g, x), q * dot(g, y), q * dot(g, z)
            for e in lay["elements"]:
                out.append({"type": "distributed", "data": {"elementId": e, "qYI": qy, "qYJ": qy, "qZI": qz, "qZJ": qz,
                                                            "qXI": qx, "qXJ": qx}})
        else:
            raise ValueError(f"Phase 0 adapter does not read {ld['type']} loads")
    return out


def read_case(res, req, ids, layout):
    """One case's engine results in contract form."""
    names = {v: k for k, v in ids.items()}
    disp = {d["nodeId"]: d for d in res["displacements"]}
    forces = {f["elementId"]: f for f in res["elementForces"]}
    out = {
        "displacements": [{"node": names[n], **{k: disp[n][k] for k in DOFS}} for n in sorted(names) if n in disp],
        "reactions": [{"node": names[r["nodeId"]], "f": [r["fx"], r["fy"], r["fz"]], "m": [r["mx"], r["my"], r["mz"]]}
                      for r in res["reactions"]],
        "members": [],
    }
    for mid, lay in layout.items():
        x_ax, y_ax, z_ax = lay["axes"]
        n_st = len(lay["nodes"])
        stations = []
        ui = [disp[lay["nodes"][0]][k] for k in ("ux", "uy", "uz")]
        uj = [disp[lay["nodes"][-1]][k] for k in ("ux", "uy", "uz")]
        for i, node in enumerate(lay["nodes"]):
            t = i / (n_st - 1)
            if i < n_st - 1:
                f, side = forces[lay["elements"][i]], "Start"
            else:
                f, side = forces[lay["elements"][-1]], "End"
            g = lambda k: f[k + side]
            # Stabileo gives internal forces at each end in its own signs; Konstrui's are:
            # N positive in tension, My positive with tension on the local -z face (sagging for a beam).
            u = [disp[node][k] for k in ("ux", "uy", "uz")]
            rel = [u[d] - (ui[d] + t * (uj[d] - ui[d])) for d in range(3)]
            stations.append({"x": round(t * lay["length"], 9), "N": g("n"), "Vy": g("vy"), "Vz": g("vz"), "T": g("mx"),
                             "My": g("my"), "Mz": g("mz"), "dy": dot(rel, y_ax), "dz": dot(rel, z_ax)})
        out["members"].append({"id": mid, "stations": stations})
    return out


def combine(cases, factors):
    def mix(get):
        return sum(fac * get(cases[c]) for c, fac in factors.items())
    base = cases[next(iter(factors))]
    out = {"displacements": [], "reactions": [], "members": []}
    for i, d in enumerate(base["displacements"]):
        out["displacements"].append({"node": d["node"], **{k: mix(lambda r: r["displacements"][i][k]) for k in DOFS}})
    for i, r in enumerate(base["reactions"]):
        out["reactions"].append({"node": r["node"], "f": [mix(lambda c: c["reactions"][i]["f"][j]) for j in range(3)],
                                 "m": [mix(lambda c: c["reactions"][i]["m"][j]) for j in range(3)]})
    for i, m in enumerate(base["members"]):
        st = []
        for j, s in enumerate(m["stations"]):
            st.append({"x": s["x"], **{k: mix(lambda c: c["members"][i]["stations"][j][k])
                                       for k in ("N", "Vy", "Vz", "T", "My", "Mz", "dy", "dz")}})
        out["members"].append({"id": m["id"], "stations": st})
    return out


def analyse(req, engine_path=DEFAULT_ENGINE):
    reasons = refuse(req)
    if reasons:
        raise Unsupported("This adapter cannot run the request as given: " + "; ".join(reasons))
    check_geometry(req)
    model, ids, layout = translate(req)
    eng = Engine(engine_path)
    try:
        info = eng.call("engine.info")
        cases = {}
        for case in req["load_cases"]:
            model["loads"] = case_loads(case, ids, layout)
            cases[case["id"]] = read_case(eng.call("linear3d", {"input": model}), req, ids, layout)
    finally:
        eng.close()
    results = [{"case": c, **r} for c, r in cases.items()]
    for comb in req["analysis"].get("combinations", []):
        results.append({"combination": comb["id"], **combine(cases, comb["factors"])})
    return {"format": "konstrui.analysis-result", "version": 1,
            "engine": {"name": "stabileo", "version": engine_version(info), "adapter": "phase0-python"},
            "units": req["units"], "results": results, "warnings": []}


def engine_version(info):
    """The engine program's engine.info answer gives hostVersion, engineVersion and engineCommit
    (host/src/methods.rs); an empty version would hide which engine produced the numbers."""
    parts = [str(info[k]) for k in ("engineVersion", "engineCommit", "hostVersion") if info.get(k)]
    if not parts:
        raise RuntimeError("engine.info gave no version")
    return " ".join(parts)


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("request")
    ap.add_argument("answer")
    ap.add_argument("--engine", default=DEFAULT_ENGINE)
    a = ap.parse_args()
    ans = analyse(json.load(open(a.request, encoding="utf8")), a.engine)
    json.dump(ans, open(a.answer, "w", encoding="utf8", newline="\n"), indent=1)
