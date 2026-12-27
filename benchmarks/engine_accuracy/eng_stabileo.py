"""Stabileo (konstrui-engine program) adapter: neutral model -> host protocol v1."""
import json, os, struct, subprocess, time
import numpy as np
from model import local_axes, truss_only_nodes

HERE = os.path.dirname(os.path.abspath(__file__))
BIN = os.environ.get("KONSTRUI_ENGINE", os.path.join(HERE, "..", "..", "target", "release", "konstrui-engine"))


class Engine:
    def __init__(self):
        self.p = subprocess.Popen([BIN], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        self.n = 0

    def call(self, method, params=None):
        self.n += 1
        body = json.dumps({"v": 1, "id": self.n, "method": method, "params": params or {}}).encode()
        self.p.stdin.write(struct.pack("<I", len(body)) + body)
        self.p.stdin.flush()
        ln = struct.unpack("<I", self.p.stdout.read(4))[0]
        r = json.loads(self.p.stdout.read(ln))
        if not r["ok"]:
            raise RuntimeError(f"{method}: {r['error']['code']}: {r['error']['message'][:400]}")
        return r["result"], r["stats"]

    def close(self):
        try:
            self.call("shutdown")
        except Exception:
            pass
        self.p.wait(timeout=10)


_ENGINE = None


def engine():
    global _ENGINE
    if _ENGINE is None:
        _ENGINE = Engine()
    return _ENGINE


def to_input(model):
    nodes = {str(n): {"id": n, "x": p[0], "y": p[1], "z": p[2]} for n, p in model["nodes"].items()}
    mats = {str(k): {"id": k, "e": v["E"] / 1000.0, "nu": v["nu"]} for k, v in model["materials"].items()}
    secs = {}
    for k, s in model["sections"].items():
        d = {"id": k, "a": s["A"], "iy": s["Iy"], "iz": s["Iz"], "j": s["J"]}
        if s.get("Avz"):
            d["asY"] = s["Avz"]   # engine: as_y pairs with iy (shear along local z)
        if s.get("Avy"):
            d["asZ"] = s["Avy"]
        secs[str(k)] = d
    els = {}
    for mid, m in model["members"].items():
        R, L = local_axes(model, mid)
        e = {"id": mid, "type": m.get("type", "frame"), "nodeI": m["i"], "nodeJ": m["j"],
             "materialId": m["mat"], "sectionId": m["sec"],
             "localYx": R[1, 0], "localYy": R[1, 1], "localYz": R[1, 2]}
        rel = m.get("rel", ())
        for key, name in [("myi", "releaseMyStart"), ("myj", "releaseMyEnd"), ("mzi", "releaseMzStart"), ("mzj", "releaseMzEnd")]:
            if key in rel:
                e[name] = True
        els[str(mid)] = e
    sups = {}
    restrained = {n: list(r) for n, r in model["supports"].items()}
    for n in truss_only_nodes(model):
        r = restrained.setdefault(n, [False] * 6)
        r[3] = r[4] = r[5] = True
    for n, r in restrained.items():
        d = {"nodeId": n, "rx": r[0], "ry": r[1], "rz": r[2], "rrx": r[3], "rry": r[4], "rrz": r[5]}
        sups[str(n)] = d
    for n, kk in model["springs"].items():
        d = sups.setdefault(str(n), {"nodeId": n, "rx": False, "ry": False, "rz": False, "rrx": False, "rry": False, "rrz": False})
        for i, name in enumerate(["kx", "ky", "kz", "krx", "kry", "krz"]):
            if kk[i]:
                d[name] = kk[i]
    loads = []
    for n, f in model["nodal"]:
        loads.append({"type": "nodal", "data": dict(zip(["nodeId", "fx", "fy", "fz", "mx", "my", "mz"], [n] + [float(x) for x in f]))})
    for mid, q in model["udl"]:
        R, L = local_axes(model, mid)
        ql = R @ np.array(q, float)
        loads.append({"type": "distributed", "data": {"elementId": mid, "qXI": ql[0], "qXJ": ql[0], "qYI": ql[1], "qYJ": ql[1], "qZI": ql[2], "qZJ": ql[2]}})
    quads = {str(k): {"id": k, "nodes": q["nodes"], "materialId": q["mat"], "thickness": q["t"]} for k, q in model["quads"].items()}
    for qid, p in model["pressure"]:
        loads.append({"type": "quadPressure", "data": {"elementId": qid, "pressure": -p}})  # engine: + along quad normal
    inp = {"nodes": nodes, "materials": mats, "sections": secs or {"1": {"id": 1, "a": 1, "iy": 1, "iz": 1, "j": 1}},
           "elements": els, "supports": sups, "loads": loads}
    if quads:
        inp["quads"] = quads
    if model["masses"]:
        inp["masses"] = {"nodal": [{"nodeId": n, "mass": m} for n, m in model["masses"].items()]}
    return inp


def parse(res, model):
    disp = {d["nodeId"]: np.array([d[k] for k in ("ux", "uy", "uz", "rx", "ry", "rz")]) for d in res["displacements"]}
    reac = {r["nodeId"]: np.array([r[k] for k in ("fx", "fy", "fz", "mx", "my", "mz")]) for r in res["reactions"]}
    forces = {}
    for f in res.get("elementForces", []):
        forces[f["elementId"]] = f
    return {"disp": disp, "reac": reac, "forces": forces}


def linear(model):
    t = time.perf_counter()
    r, st = engine().call("linear3d", {"input": to_input(model)})
    out = parse(r, model)
    out["time"] = time.perf_counter() - t
    out["solveMs"] = st.get("solveMs")
    return out


def pdelta(model, max_iter=50, tol=1e-10):
    r, st = engine().call("pdelta3d", {"input": to_input(model), "options": {"maxIter": max_iter, "tolerance": tol}})
    base = r.get("results", r)
    out = parse(base, model)
    out["raw_keys"] = list(r.keys())
    return out


def corotational(model, n_inc=20, max_iter=50, tol=1e-10):
    r, st = engine().call("corotational3d", {"input": to_input(model), "options": {"maxIter": max_iter, "tolerance": tol, "nIncrements": n_inc}})
    base = r.get("results", r)
    out = parse(base, model)
    out["raw_keys"] = list(r.keys())
    return out


def buckling(model, n=3):
    r, st = engine().call("buckling3d", {"input": to_input(model), "options": {"numModes": n}})
    return [m["loadFactor"] for m in r["modes"]]


def modal(model, n=6):
    inp = to_input(model)
    dens = {str(k): v["rho"] * 1000.0 for k, v in model["materials"].items()}
    r, st = engine().call("modal3d", {"input": {"solver": inp, "densities": dens}, "options": {"numModes": n}})
    return [m["frequency"] for m in r["modes"]], r
