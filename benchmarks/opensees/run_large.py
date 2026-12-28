"""Large displacements (corotational), elastic: the engine against OpenSees' Corotational frames and corotational trusses,
and both against published or exact answers."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, math, sys
import numpy as np
from multiprocessing import Pool
from kengine import Engine, EngineError, known_issues
from opsmodel import OpsModel, engine_results
from isolate import isolated
from mesh import subdivide, strip
from run_second import frames2, frames3
from cases_linear import *

def scale(m, k):
    m = json.loads(json.dumps(m))
    for l in m["loads"]:
        d = l["data"]
        for q in d:
            if q in ("fx","fy","fz","mx","my","mz","qI","qJ","qYI","qYJ","qZI","qZJ","p","py","pz","px"): d[q] = d[q]*k if d[q] is not None else None
    return m

def cases():
    c = {}; L = 5.0; EI = 2e8*8e-5; one = lambda n, f, sup={1:"fixed"}: model2({i+1: (L*i/n, 0) for i in range(n+1)}, [(i+1,i+2,"A") for i in range(n)], sup, [f])
    # published: Mattiasson 1981 (elliptic integrals), inextensible: drop/L at PL2/EI = 1, 5, 10
    for k, v, u in ((1, .30172, .05643), (5, .71379, .38763), (10, .81061, .55500)):
        c[f"cantilever, tip load {k} EI/L2"] = (2, lambda n, k=k: one(n, nodal2(n+1, 0, -k*EI/L**2)), {"uz": -v*L, "ux": -u*L})
    c["cantilever rolled into a half circle"] = (2, lambda n: one(n, nodal2(n+1, 0, 0, math.pi*EI/L)), {"ux": -L, "uz": 2*L/math.pi})
    c["cantilever rolled into a full circle"] = (2, lambda n: one(n, nodal2(n+1, 0, 0, 2*math.pi*EI/L)), {"ux": -L, "uz": 0.0})
    # shallow two-bar truss below its limit load: exact by hand
    def toggle(n): return model2({1:(0,0),2:(2,.2),3:(4,0)}, [(1,2,"brace",dict(type="truss")),(2,3,"brace",dict(type="truss"))], {1:"pinned",3:"pinned"}, [nodal2(2, 0, -120)])
    A = 1; c["shallow two-bar truss, 120 kN"] = (2, toggle, None)
    c["two-storey frame, large sway"] = (2, lambda n: subdivide(model2({1:(0,0),2:(0,4),3:(6,4),4:(6,0),5:(0,8),6:(6,8)}, [(1,2,"A"),(2,3,"A"),(3,4,"A"),(2,5,"A"),(5,6,"A"),(6,3,"A")], {1:"fixed",4:"fixed"}, [nodal2(5, 150, -200), nodal2(6, 0, -200), nodal2(2, 100, -100)]), n, 2), None)
    # Bathe & Bolourchi 45 degree bend: R 100, unit square section, E 1e7, tip load 600; tip at (15.9, 47.2, 53.4) with 8 straight pieces (Simo & Vu-Quoc 13.4 etc. differ in the third figure)
    def bend(n):
        R = 100.0; N = {i+1: (R*math.sin(math.pi/4*i/n), R*(1-math.cos(math.pi/4*i/n)), 0) for i in range(n+1)}
        m = model3(N, [(i+1, i+2, "A") for i in range(n)], {1:"111111"}, [nodal(n+1, 0, 0, 600)]); s = m["sections"]
        for q in s.values(): q.update(a=1.0, iy=1/12, iz=1/12, j=.1406 if False else 1/6); q.pop("asY", None); q.pop("asZ", None)
        m["materials"] = {k: dict(v, e=1e4, nu=0.0) for k, v in m["materials"].items()}; return m
    c["45 degree bend, 600 out of plane"] = (3, bend, {"ux": 47.2-70.71, "uy": 15.9-29.29, "uz": 53.4})
    c["3D portal, large sway both ways"] = (3, lambda n: subdivide(model3({1:(0,0,0),2:(0,0,4),3:(5,0,4),4:(5,0,0),5:(5,4,4),6:(5,4,0)}, [(1,2,"A"),(2,3,"A"),(3,4,"A"),(3,5,"A"),(5,6,"A")], {1:"111111",4:"111111",6:"111111"}, [nodal(2, 60, 20, -100), nodal(5, 0, 50, -150)]), n, 3), None)
    def dome(n):
        N = {1: (0, 0, .6)}; E = []
        for i in range(6): a = math.pi/3*i; N[2+i] = (2.5*math.cos(a), 2.5*math.sin(a), .45); N[8+i] = (5*math.cos(a+math.pi/6), 5*math.sin(a+math.pi/6), 0)
        for i in range(6): j = (i+1) % 6; E += [(1, 2+i), (2+i, 2+j), (2+i, 8+i), (2+i, 8+(i+5) % 6)]
        return model3(N, [(a, b, "brace", dict(type="truss")) for a, b in E], {8+i: "111000" for i in range(6)}, [nodal(1, 0, 0, -25)])
    c["shallow truss dome, 24 bars"] = (3, dome, None)
    for name, f in (("gable frame", 2.0), ("sway portal, fixed feet", 1.5), ("braced portal, pinned beams", 1.0)):
        c[f"{name}, load x {f}"] = (2, lambda n, name=name, f=f: subdivide(scale(frames2()[name], f), n, 2), None)
    return c

def compare(name, n, steps=20):
    ndm, make, exact = cases()[name]; m = make(n); row = dict(case=name, n=n, dim=ndm); eng = Engine()
    try: r = eng.call(f"corotational{ndm}d", strip(m), maxIter=100, tolerance=1e-9, nIncrements=steps)
    except EngineError as x: row["error"] = str(x)[:250]; return row
    row["converged"], row["warnings"] = r["converged"], known_issues(r)+known_issues(r["results"]); a = engine_results(r["results"], ndm)
    try: b = isolated(lambda: OpsModel(m, ndm, transf="Corotational", release="hinge", loads="split", corot_truss=True).solve_nonlinear(steps=steps, tol=1e-10, maxit=100))
    except RuntimeError as x: row["ops_error"] = str(x)[:150]; b = None
    if exact:
        last = max(m["nodes"].values(), key=lambda q: q["id"])["id"]; k = ("ux","uz","ry") if ndm == 2 else ("ux","uy","uz")
        row["exact"] = {q: [round(d["disp"][last][k.index(q)], 5) if d else None for d in (a, b)]+[round(v, 5)] for q, v in exact.items()}
    if b is None: return row
    N = [k for k in b["disp"] if k in a["disp"]]; X = np.array([a["disp"][k][:ndm] for k in N]); Y = np.array([b["disp"][k][:ndm] for k in N]); row["disp"] = float(np.abs(X-Y).max()/np.abs(Y).max()); row["umax"] = float(np.abs(Y).max())
    X, Y = (np.array([d["reac"][k][:ndm] for k in b["reac"]]) for d in (a, b)); row["reac"] = float(np.abs(X-Y).max()/max(np.abs(Y).max(), 1e-3*max(abs(v) for f in b["forces"].values() for v in f.values())))
    bend = ("mStart","mEnd") if ndm == 2 else ("mxStart","myStart","mzStart","mxEnd","myEnd","mzEnd")
    for lab, ks in (("axial", ("nStart","nEnd")), ("moment", bend)):
        X, Y = (np.array([[d["forces"][e].get(k, 0.0) for k in ks] for e in b["forces"]]) for d in (a, b)); 
        if np.abs(Y).max() > 1e-6: row[lab] = float(np.abs(X-Y).max()/np.abs(Y).max())
    return row

if __name__ == "__main__":
    J = [(c, n) for c in cases() for n in ((1,) if "truss" in c else (4, 8, 16) if "3D" in c or "frame" in c or "portal" in c else (8, 16, 32))]
    with Pool(4) as p: R = p.starmap(compare, J, chunksize=1)
    json.dump(R, open("results/large.json", "w"), indent=0)
    for r in R: print(f"{r['case']:42s} n={r['n']:<3d}", " ".join(f"{k} {r[k]:.1e}" for k in ("disp","reac","axial","moment","umax") if k in r), r.get("exact", ""), "" if r.get("converged") else "NOT CONVERGED", r.get("warnings"), r.get("error", ""), r.get("ops_error", ""))
