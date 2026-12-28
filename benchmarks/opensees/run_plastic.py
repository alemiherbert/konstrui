"""Yielding structures: fibre sections against OpenSees' dispBeamColumn with the same fibres, plastic collapse loads
against an OpenSees push-over with elastic-perfectly plastic hinges and against the exact limit load (linear programming)."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, math, random, sys
import numpy as np
from multiprocessing import Pool
from kengine import Engine, EngineError, known_issues
from isolate import isolated
from cases_linear import *
from mesh import subdivide, strip
import openseespy.opensees as ops

# -- fibre sections ---------------------------------------------------------------------------------------------------
STEEL = dict(type="steel_bilinear", e=200000.0, fy=250.0, hardening_ratio=.01)
CONC = dict(type="concrete_hognestad", fc=30.0, eps_c0=.002, eps_cu=.0035, ft=0.0)
def rect(b, h, ny, nz=1, mat=0): return [dict(y=h*((i+.5)/ny-.5), z=b*((k+.5)/nz-.5), area=b*h/ny/nz, material_idx=mat) for i in range(ny) for k in range(nz)]
def steel_i(h=.3, b=.15, tf=.0107, tw=.0071, nz=8):
    f = [dict(y=s*(h/2-tf*(i+.5)/2), z=b*((k+.5)/nz-.5), area=b*tf/2/nz, material_idx=0) for s in (1, -1) for i in range(2) for k in range(nz)]
    return dict(fibers=f+[dict(y=(h-2*tf)*((i+.5)/12-.5), z=0.0, area=(h-2*tf)*tw/12, material_idx=0) for i in range(12)], materials=[STEEL])
def rc(b=.3, h=.5): return dict(fibers=rect(b, h, 20, 6, 0)+[dict(y=y*(h/2-.05), z=z*(b/2-.05), area=5e-4, material_idx=1) for y in (1, -1) for z in (1, -1)], materials=[CONC, STEEL])
def camel(d): return {{"material_idx": "materialIdx", "hardening_ratio": "hardening_ratio"}.get(k, k): v for k, v in d.items()}
def props(s):
    A = sum(f["area"] for f in s["fibers"]); return dict(a=A, iz=sum(f["area"]*f["y"]**2 for f in s["fibers"]), iy=sum(f["area"]*f["z"]**2 for f in s["fibers"]) or 1e-5, j=1e-6)

def fibre_ops(m, ndm, sec, nip, steps, only=None):
    """displacements after each load step"""
    def f():
        ops.wipe(); ops.model("basic", "-ndm", ndm, "-ndf", 3 if ndm == 2 else 6); from opsmodel import local_axes_3d
        X = {n["id"]: [n["x"], n["z"]] if ndm == 2 else [n["x"], n["y"], n["z"]] for n in m["nodes"].values()}
        for n, c in X.items(): ops.node(n, *c)
        for s in m["supports"].values(): ops.fix(s["nodeId"], *({"fixed": (1,1,1), "pinned": (1,1,0), "rollerX": (0,1,0)}[s["type"]] if ndm == 2 else [int(s[k]) for k in ("rx","ry","rz","rrx","rry","rrz")]))
        for i, q in enumerate(sec["materials"]):
            if q["type"].startswith("steel"): ops.uniaxialMaterial("Steel01", i+1, q["fy"]*1000, q["e"]*1000, q["hardening_ratio"])
            else: ops.uniaxialMaterial("Concrete01", i+1, -q["fc"]*1000, -q["eps_c0"], -.85*q["fc"]*1000, -q["eps_cu"])
        p = m["sections"]["1"]; G = m["materials"]["1"]["e"]*1000/2/(1+m["materials"]["1"]["nu"])
        ops.section("Fiber", 1, *(["-GJ", G*p["j"]] if ndm == 3 else []))
        for q in sec["fibers"]: ops.fiber(q["y"], q["z"], q["area"], q["material_idx"]+1)
        ops.beamIntegration("Lobatto", 1, 1, nip)
        for e in m["elements"].values():
            a, b = e["nodeI"], e["nodeJ"]
            if ndm == 2: ops.geomTransf("Linear", e["id"])
            else: ops.geomTransf("Linear", e["id"], *map(float, local_axes_3d(np.array(X[a]), np.array(X[b]), e)[2]))
            ops.element("dispBeamColumn", e["id"], a, b, e["id"], 1)
        ops.timeSeries("Linear", 1); ops.pattern("Plain", 1, 1)
        for l in m["loads"]: d = l["data"]; ops.load(d["nodeId"], *([d["fx"], d["fz"], d["my"]] if ndm == 2 else [d[k] for k in ("fx","fy","fz","mx","my","mz")]))
        ops.constraints("Plain"); ops.numberer("RCM"); ops.system("UmfPack"); ops.test("NormDispIncr", 1e-12, 200); ops.algorithm("KrylovNewton" if only else "Newton"); ops.integrator("LoadControl", 1/steps); ops.analysis("Static"); out = []
        for k in range(steps):
            if ops.analyze(1): break
            out.append({n: ops.nodeDisp(n) for n in X})
        return out
    return isolated(f)

def fibre_cases():
    c = {}; P = props
    def three(sec, load, n=6, L=3.0): m = model3({i+1: (0, 0, L*i/n) for i in range(n+1)}, [(i+1, i+2, "A") for i in range(n)], {1: "111111"}, [nodal(n+1, *load)]); m["sections"] = {"1": dict(P(sec), id=1)}; m["materials"] = {"1": dict(id=1, e=200000.0, nu=.3)}; return m
    c["steel cantilever, bending past yield"] = (3, steel_i(), three(steel_i(), (0, 52, 0)))
    c["steel cantilever, axial load and bending"] = (3, steel_i(), three(steel_i(), (0, 45, -500)))
    c["concrete cantilever, axial load and bending"] = (3, rc(), three(rc(), (0, 95, -900)))
    c["steel column, bending both ways"] = (3, steel_i(), three(steel_i(), (4, 40, -300, 0, 0, .5)))
    c["concrete column, bending both ways"] = (3, rc(), three(rc(), (30, 60, -900)))
    m = subdivide(model3({1:(0,0,0),2:(0,0,3.5),3:(6,0,3.5),4:(6,0,0)}, [(1,2,"A",dict(rollAngle=90.0)),(2,3,"A",dict(rollAngle=90.0)),(3,4,"A",dict(rollAngle=90.0))], {1:"111111",4:"111111"}, [nodal(2, 170, 0, -200), nodal(3, 0, 0, -200)]), 6, 3); m["sections"] = {"1": dict(P(steel_i()), id=1)}; m["materials"] = {"1": dict(id=1, e=200000.0, nu=.3)}
    for e in m["elements"].values(): e["sectionId"] = 1; e["materialId"] = 1
    c["steel portal pushed sideways"] = (3, steel_i(), strip(m)); return c

def fibre(eng, name, nip=5, steps=20):
    ndm, sec, m = fibre_cases()[name]; sec2 = dict(materials=sec["materials"], fibers=[camel(f) for f in sec["fibers"]])
    r = eng.call("fiberNonlinear%dd" % ndm, dict(solver=m, fiberSections={"1": sec2}, nIntegrationPoints=nip, maxIter=200, tolerance=1e-10, nIncrements=steps))
    b = fibre_ops(m, ndm, sec, nip, steps); k = ("ux","uz","ry") if ndm == 2 else ("ux","uy","uz","rx","ry","rz"); a = [{d["nodeId"]: [d[q] for q in k] for d in h["displacements"]} for h in r["history"]]; n = min(len(a), len(b))
    if len(a) == len(b)+1: a = a[1:]
    top = max(m["nodes"].values(), key=lambda q: q["id"])["id"]; E = [max(np.abs(np.array([x[i][:ndm] for i in y])-np.array([y[i][:ndm] for i in y])).max() for _ in (0,))/np.abs(np.array([y[i][:ndm] for i in y])).max() for x, y in zip(a, b)]
    el = np.abs(np.array(list(b[0].values()))[:, :ndm]).max()*len(b); return dict(case=name, steps=(len(a), len(b)), worst=float(max(E)), last=float(E[-1]), yielded=round(float(np.abs(np.array(list(b[-1].values()))[:, :ndm]).max()/el), 2), status=r["status"], warnings=known_issues(r)+known_issues(r["results"]))

# -- plastic collapse -------------------------------------------------------------------------------------------------
def collapse_ops(m, mp, cap=None):
    """push-over with rigid-plastic springs at every member end; loads are at nodes. Returns the largest load factor reached."""
    def f():
        ops.wipe(); ops.model("basic", "-ndm", 2, "-ndf", 3); X = {n["id"]: [n["x"], n["z"]] for n in m["nodes"].values()}; g = max(X); EI = {}
        for n, c in X.items(): ops.node(n, *c)
        for s in m["supports"].values(): ops.fix(s["nodeId"], *{"fixed": (1,1,1), "pinned": (1,1,0), "rollerX": (0,1,0)}[s["type"]])
        ops.geomTransf("Linear", 1); t = 0
        for e in m["elements"].values():
            s = m["sections"][str(e["sectionId"])]; E = m["materials"][str(e["materialId"])]["e"]*1000; L = math.dist(X[e["nodeI"]], X[e["nodeJ"]]); end = []
            for n in (e["nodeI"], e["nodeJ"]):      # a trace of hardening (1e-9) keeps the equations solvable
                g += 1; t += 1; ops.node(g, *X[n]); ops.equalDOF(n, g, 1, 2); k = 1e3*E*s["iz"]/L; ops.uniaxialMaterial("Steel01", t, mp[str(e["sectionId"])], k, 1e-9); ops.element("zeroLength", 10000+t, n, g, "-mat", t, "-dir", 6); end.append(g)
            ops.element("elasticBeamColumn", e["id"], *end, s["a"], E, s["iz"], 1)
        ops.timeSeries("Linear", 1); ops.pattern("Plain", 1, 1)
        for l in m["loads"]: d = l["data"]; ops.load(d["nodeId"], d["fx"], d["fz"], d["my"])
        ops.constraints("Transformation"); ops.numberer("RCM"); ops.system("UmfPack"); ops.test("NormDispIncr", 1e-9, 100); ops.algorithm("Newton"); ops.integrator("LoadControl", .02); ops.analysis("Static", "-noWarnings")
        big = lambda: max(((n, d) for n in X for d in (1, 2)), key=lambda q: abs(ops.nodeDisp(*q)))
        n, d = 0, 0
        for i in range(4000):      # raise the load until something moves half a metre: that shows what moves when the frame falls
            if ops.analyze(1): break
            n, d = big()
            if abs(ops.nodeDisp(n, d)) > .5: break
        if not n: return 0.0
        s = math.copysign(1, ops.nodeDisp(n, d)); lam = []; ops.reset(); ops.integrator("DisplacementControl", n, d, s*1e-3)
        for i in range(500):
            for how in (("Newton",), ("KrylovNewton",), ("NewtonLineSearch",), ("ModifiedNewton", "-initial")):
                ops.algorithm(*how)
                if ops.analyze(1) == 0: break
            else: break
            lam.append(ops.getTime())
        if len(lam) < 200: raise RuntimeError("push-over did not get far enough")
        return max(lam)
    return isolated(f)

def collapse_lp(m, mp):
    """the exact plastic limit load: most load that some set of member forces can carry without passing Mp anywhere (static theorem)"""
    from scipy.optimize import linprog
    X = {n["id"]: np.array([n["x"], n["z"]]) for n in m["nodes"].values()}; dof = {}; fix = {s["nodeId"]: {"fixed": (1,1,1), "pinned": (1,1,0), "rollerX": (0,1,0)}[s["type"]] for s in m["supports"].values()}
    for n in X:
        for k in range(3):
            if not fix.get(n, (0,0,0))[k]: dof[n, k] = len(dof)
    E = list(m["elements"].values()); A = np.zeros((len(dof), 3*len(E)+1)); b = np.zeros(len(dof)); lim = []
    for i, e in enumerate(E):      # unknowns N, Mi, Mj (end moments, anticlockwise)
        a, c = e["nodeI"], e["nodeJ"]; v = X[c]-X[a]; L = np.hypot(*v); t = v/L; n = np.array([-t[1], t[0]])
        for node, s in ((a, 1), (c, -1)):
            for k in (0, 1):
                if (node, k) in dof: A[dof[node, k], 3*i] += -s*t[k]; A[dof[node, k], 3*i+1] += s*n[k]/L; A[dof[node, k], 3*i+2] += s*n[k]/L
        if (a, 2) in dof: A[dof[a, 2], 3*i+1] += 1
        if (c, 2) in dof: A[dof[c, 2], 3*i+2] += 1
        M = mp[str(e["sectionId"])]; lim += [(None, None), (-M, M), (-M, M)]
    for l in m["loads"]:
        d = l["data"]
        for k, q in enumerate(("fx","fz","my")):
            if (d["nodeId"], k) in dof: A[dof[d["nodeId"], k], -1] -= d[q]
    r = linprog(np.r_[np.zeros(3*len(E)), -1], A_eq=A, b_eq=b, bounds=lim+[(0, None)], method="highs"); return -r.fun if r.status == 0 else None

def collapse(eng, m, mp):
    """The engine's 2D collapse analysis withholds every answer (PL-2D-INVARIANCE), so the plane frame is given to the 3D one, held in its plane"""
    q = json.loads(json.dumps(m)); fix = {"fixed": "111111", "pinned": "111101", "rollerX": "011101"}; sup = {s["nodeId"]: fix[s["type"]] for s in m["supports"].values()}
    n = model3({k["id"]: (k["x"], 0, k["z"]) for k in m["nodes"].values()}, [(e["nodeI"], e["nodeJ"], "A") for e in m["elements"].values()], {k["id"]: sup.get(k["id"], "010101") for k in m["nodes"].values()},
        [nodal(l["data"]["nodeId"], l["data"]["fx"], 0, l["data"]["fz"], 0, 0, 0) for l in m["loads"]]); n["materials"] = m["materials"]
    n["sections"] = {k: dict(id=int(k), a=s["a"], iy=s["iz"], iz=s["iz"], j=s["iz"]) for k, s in m["sections"].items()}
    for e, f in zip(n["elements"].values(), m["elements"].values()): e["sectionId"], e["materialId"] = f["sectionId"], f["materialId"]
    r = eng.call("plastic3d", dict(solver=n, sections={k: dict(a=s["a"], iy=s["iz"], iz=s["iz"], materialId=1) for k, s in m["sections"].items()}, materials={k: dict(fy=250.0) for k in m["materials"]}, mpOverrides={k: [v, v*1000] for k, v in mp.items()}))
    return r["collapseFactor"], r

def random_frame(seed):
    r = random.Random(seed); nb, ns = r.randint(1, 3), r.randint(1, 3); X = [0]; Z = [0]
    for _ in range(nb): X.append(X[-1]+round(r.uniform(3, 9), 1))
    for _ in range(ns): Z.append(Z[-1]+round(r.uniform(3, 5), 1))
    t = lambda i, j: 1+i+j*(nb+1); N = {t(i, j): (X[i], Z[j]) for i in range(nb+1) for j in range(ns+1)}; E = []; L = []; g = max(N)
    for j in range(ns):
        for i in range(nb+1): E.append((t(i, j), t(i, j+1), r.choice(["A","B","C"])))
    for j in range(1, ns+1):
        L.append(nodal2(t(0, j), round(r.uniform(5, 60), 1)))
        for i in range(nb):
            s = r.choice(["A","B","C"]); g += 1; N[g] = (X[i]+(X[i+1]-X[i])*r.choice([.5, .5, .33, .7]), Z[j]); E += [(t(i, j), g, s), (g, t(i+1, j), s)]; L.append(nodal2(g, 0, -round(r.uniform(20, 200), 1)))
    m = model2(N, E, {t(i, 0): r.choice(["fixed","fixed","pinned"]) for i in range(nb+1)}, L); return m, {k: round(r.uniform(60, 400), 1) for k in m["sections"]}

def one(seed):
    global ENG
    if "ENG" not in globals(): ENG = Engine()
    m, mp = random_frame(seed); row = dict(seed=seed, members=len(m["elements"]))
    try: row["engine"], r = collapse(ENG, m, mp); row["warnings"] = known_issues(r)+r.get("warnings", [])[:2]; row["hinges"] = len(r["hinges"])
    except EngineError as x: row["error"] = str(x)[:160]
    row["lp"] = collapse_lp(m, mp)
    try: row["ops"] = collapse_ops(m, mp)
    except RuntimeError as x: row["ops_error"] = str(x)[:100]
    return row

if __name__ == "__main__":
    eng = Engine(); out = dict(fibre=[], collapse=[])
    for name in fibre_cases():
        try: r = fibre(eng, name)
        except EngineError as x: print(name, "REFUSED", str(x)[:300]); continue
        out["fibre"].append(r); print(f"{name:55s} worst over all steps {r['worst']:.1e}, last {r['last']:.1e}; steps done {r['steps']}; displacement/elastic {r['yielded']} {r['status']} {r['warnings']}")
    N = int(sys.argv[1]) if len(sys.argv) > 1 else 200
    with Pool(4) as p: R = p.map(one, range(1, N+1), chunksize=4)
    out["collapse"] = R; json.dump(out, open("results/plastic.json", "w"), indent=0); A = [r for r in R if "engine" in r and r["lp"]]
    print(f"collapse: {len(R)} random frames, engine answered {len(A)}; against the exact limit load: worst {max(abs(r['engine']/r['lp']-1) for r in A):.1e}; OpenSees against it: worst {max(abs(r['ops']/r['lp']-1) for r in A if 'ops' in r):.1e}, median {np.median([abs(r['ops']/r['lp']-1) for r in A if 'ops' in r]):.1e}")
    for r in sorted(A, key=lambda r: -abs(r["engine"]/r["lp"]-1))[:4]+sorted(A, key=lambda r: -abs(r.get("ops", r["lp"])/r["lp"]-1))[:3]: print("   ", r)
    print("   errors", __import__("collections").Counter(r.get("error", r.get("ops_error", ""))[:120] for r in R).most_common(4))
