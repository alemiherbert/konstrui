"""Shows that the comparison can fail. The engine is given a slightly wrong model each time (OpenSees keeps the right one)
and the difference must come out far above the 1e-6 that counts as agreement."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import copy, json
import numpy as np
from kengine import Engine
from opsmodel import OpsModel, engine_results
from compare import errors
from isolate import isolated
from cases_linear import *
from run_second import size
from run_dynamic import round_j, ops_modes, RHO
from shells import ShellModel
from run_shells import CASES
eng = Engine(); OUT = []
def add(name, right, wrong, tol): OUT.append(dict(mistake=name, before=right, after=wrong, caught=wrong > 10*tol, tolerance=tol)); print(f"{name:66s} right model {right:.0e}   with the mistake {wrong:.0e}   {'caught' if wrong > 10*tol else 'MISSED'}")

def frame():
    m = building(2, 1, 2); m["elements"]["1"]["rollAngle"] = 30.0; m["sections"]["2"].update(asY=.008, asZ=.006); o = isolated(lambda: OpsModel(m, 3, release="hinge", loads="split").solve_linear()); f = lambda q: max(v for k, v in errors(engine_results(eng.call("linear3d", q), 3), o, 3, size(m)).items()); right = f(m)
    def ed(name, g): q = copy.deepcopy(m); g(q); add(name, right, f(q), 1e-6)
    beam = next(k for k, e in m["elements"].items() if e["type"] == "frame" and any(l["data"].get("elementId") == e["id"] for l in m["loads"])); load = next(i for i, l in enumerate(m["loads"]) if l["data"].get("elementId") == int(beam)); sec = str(m["elements"][beam]["sectionId"]); key = next(k for k, v in m["loads"][load]["data"].items() if k.startswith("q") and v)
    ed("one beam section 0.1 % too stiff", lambda q: q["sections"][sec].update(iy=q["sections"][sec]["iy"]*1.001))
    ed("strong and weak axes swapped in one column", lambda q: q["elements"]["1"].update(rollAngle=120.0))
    ed("one member turned half a degree too far", lambda q: q["elements"]["1"].update(rollAngle=30.5))
    ed("one line load with the wrong sign", lambda q: q["loads"][load]["data"].update({key: -q["loads"][load]["data"][key]}))
    ed("one line load 0.1 % too large", lambda q: q["loads"][load]["data"].update({key: 1.001*q["loads"][load]["data"][key]}))
    ed("shear flexibility left out", lambda q: [s.pop(k, None) for s in q["sections"].values() for k in ("asY", "asZ")])
    ed("one end release forgotten or added", lambda q: q["elements"][beam].update(releaseMyEnd=not q["elements"][beam].get("releaseMyEnd", False)))
    ed("one support left free to turn", lambda q: next(iter(q["supports"].values())).update(rry=False))
    ed("Poisson's ratio 0.30 taken as 0.29", lambda q: q["materials"]["1"].update(nu=.29))
def vibration():
    m = round_j(building(2, 1, 2, braces=False)); m["loads"] = []; w = ops_modes(m, 3, 6)[0]; f = lambda d, q=m: max(abs(a["omega"]/b-1) for a, b in zip(eng.call("modal3d", dict(solver=q, densities=d), numModes=6)["modes"], w)); right = f(RHO)
    add("steel 1 % too heavy", right, f(dict(RHO, **{"1": 7850*1.01})), 1e-6); q = copy.deepcopy(m); q["masses"] = dict(nodal=[dict(nodeId=max(n["id"] for n in m["nodes"].values()), mass=.02)]); add("20 kg too much at one joint", right, f(RHO, q), 1e-6)
def shell():
    m, at, (a, b, c), _ = CASES["Scordelis-Lo roof"]("plates", 8); m["loads"] = m["loads"][:]; m2, *_ = CASES["clamped square plate, thickness span/40"]("quads", 8)
    def g(): ShellModel.partner = None; return ShellModel(m2, 3).solve_linear()["disp"]
    u = isolated(g); U = max(abs(x) for v in u.values() for x in v[:3]); f = lambda q: max(abs(d["uz"]-u[d["nodeId"]][2]) for d in eng.call("linear3d", q)["displacements"])/U; right = f(m2)
    q = copy.deepcopy(m2); q["quads"]["1"]["thickness"] *= 1.01; add("one shell 1 % too thick", right, f(q), 1e-6); q = copy.deepcopy(m2); q["loads"].pop(); add("pressure missing on one shell of 64", right, f(q), 1e-6)

if __name__ == "__main__":
    for f in (frame, vibration, shell): f()
    json.dump(OUT, open("results/deliberate_errors.json", "w"), indent=0); print(f"{sum(o['caught'] for o in OUT)} of {len(OUT)} caught")
