"""Shells: the engine's four elements against their OpenSees partners on the same mesh, and both against textbook values as the mesh gets finer."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, math, sys
import numpy as np
from multiprocessing import Pool
from shells import *
from kengine import Engine, EngineError, known_issues
from isolate import isolated

def D(E, nu, t): return E*1000*t**3/12/(1-nu**2)
edge = lambda x: x < 1e-12 or x > 1-1e-12

# each case: function of (kind, n) -> model, node lookup, where to look (a, b, component), textbook value
def plate(sup, a=4.0, b=4.0, t=.1, nu=.3, E=30000.0, q=-5.0, k=None, skew=0.0, **kw):
    s, c = math.sin(skew), math.cos(skew)
    def f(kind, n): m, at = panel(kind, n, n, lambda x, y: (a*x+b*y*s, b*y*c, 0), sup, E, nu, t, pressure=q, **kw); return m, at, (.5, .5, 2), k*q*a**4/D(E, nu, t) if k else None
    return f
def ss(x, y, p):      # held vertically; the rotation about the line square to the edge is held too (hard support); membrane held at corners only
    if x in (0, 1) and y in (0, 1): return "111111"
    if x in (0, 1): return "001101" if False else "001100"
    if y in (0, 1): return "001010"
clamped = lambda x, y, p: "111111" if edge(x) or edge(y) else None

def wall(kind, n):      # storey-high wall as a cantilever: 3 m wide, 9 m tall, shear along the top
    B, H, t, E, nu, P = 3.0, 9.0, .2, 30000.0, .2, 300.0; m, at = panel(kind, n, 2*n, lambda x, y: (B*x, 0, H*y), lambda x, y, p: "111111" if y == 0 else "010101", E, nu, t, edge=("top", 0.0, -P/B)); I = t*B**3/12
    return m, at, (.5, 1, 0), P*H**3/(3*E*1000*I)+P*H/(5/6*E*1000/2/(1+nu)*B*t)
def cook(kind, n):      # Cook's tapered panel, unit data scaled to these units
    P = [(0,0),(48,44),(48,60),(0,44)]; X = lambda a, b: (sum(w*p[0] for w, p in zip(((1-a)*(1-b), a*(1-b), a*b, (1-a)*b), P)), sum(w*p[1] for w, p in zip(((1-a)*(1-b), a*(1-b), a*b, (1-a)*b), P)), 0)
    m, at = panel(kind, n, n, X, lambda a, b, p: "111111" if a == 0 else "001110", 1.0, 1/3, 1.0, edge=("right", 0.0, 1000/16)); return m, at, (1, .5, 1), 23.96
def roof(kind, n):      # Scordelis-Lo roof, one quarter: R 25, L 50, t .25, 90 per area
    R, L, th = 25.0, 50.0, math.radians(40)
    m, at = panel(kind, n, n, lambda a, b: (R*math.sin(th*a), L/2*b, R*math.cos(th*a)), lambda a, b, p: "".join("1" if q else "0" for q in (a == 0 or b == 0, b == 1, b == 0, b == 1, a == 0, a == 0 or b == 1)), 4.32e5, 0.0, .25)
    sh = {}
    for el in m[kind].values():
        P = [np.array([m["nodes"][str(i)][q] for q in "xyz"]) for i in el["nodes"]]
        for i, s in zip(el["nodes"], nodal_share(P, kind)): sh[i] = sh.get(i, 0)+np.linalg.norm(s)*(-90.0)
    m["loads"] = [dict(type="nodal", data=dict(nodeId=i, fx=0.0, fy=0.0, fz=f, mx=0.0, my=0.0, mz=0.0)) for i, f in sh.items()]; return m, at, (1, 1, 2), -.3024
def cylinder(kind, n):      # pinched cylinder with end diaphragms, one eighth: R 300, L 600, t 3, E 3e6, P 1
    R, L = 300.0, 600.0
    m, at = panel(kind, n, n, lambda a, b: (R*math.sin(math.pi/2*a), L/2*b, R*math.cos(math.pi/2*a)), lambda a, b, p: "".join("1" if q else "0" for q in (a == 0 or b == 0, b == 1, a == 1 or b == 0, b == 1 or a == 1, a == 0, a == 0 or b == 1 or a == 1)), 3e6, .3, 3.0, point=[((0, 1), (0, 0, -250.0))]); 
    return m, at, (0, 1, 2), -1.8248e-5
def hemisphere(kind, n):      # pinched hemisphere with an 18 degree hole, one quarter: R 10, t .04, E 6.825e7, P 1 on the quarter
    R = 10.0; X = lambda a, b: (R*math.cos(math.radians(72*b))*math.cos(math.pi/2*a), R*math.cos(math.radians(72*b))*math.sin(math.pi/2*a), R*math.sin(math.radians(72*b)))
    def sup(a, b, p):
        s = [a == 1, a == 0, a == 0 and b == 0, a == 0, a == 1, a in (0, 1)]; return "".join("1" if q else "0" for q in s)
    m, at = panel(kind, n, n, X, sup, 6.825e7, .3, .04, point=[((0, 0), (1000.0, 0, 0)), ((1, 0), (0, -1000.0, 0))]); return m, at, (0, 0, 0), .0935
def hot_plate(kind, n):     # free plate on three corners, 30 degrees hotter on top: it curls into a sphere, the middle rises by alpha dT (a2 + b2)/8t
    a, b, t, al, dT = 4.0, 3.0, .2, 1e-5, 30.0
    m, at = panel(kind, n, n, lambda x, y: (a*x, b*y, 0), lambda x, y, p: {(0, 0): "111000", (1, 0): "011000", (0, 1): "001000"}.get((x, y)), 30000.0, .2, t, thermal=(20.0, dT, al)); return m, at, (.5, .5, 2), al*dT*(a*a+b*b)/8/t
def warm_plate(kind, n):    # the same plate warmed evenly: the far corner moves by alpha dT a
    a, b, t, al = 4.0, 3.0, .2, 1e-5; m, at = panel(kind, n, n, lambda x, y: (a*x, b*y, 0), lambda x, y, p: {(0, 0): "111000", (1, 0): "011000", (0, 1): "001000"}.get((x, y)), 30000.0, .2, t, thermal=(20.0, 0.0, al)); return m, at, (1, 1, 0), al*20*a
def tee(kind, n):       # a wall standing on the free edge of nothing: vertical cantilever plate under its own pressure, tests a plate not in the XY plane
    H, t, q, E = 3.0, .15, 4.0, 30000.0; m, at = panel(kind, n, n, lambda a, b: (.6*a, .8*a, H*b), lambda a, b, p: "111111" if b == 0 else None, E, 0.0, t, pressure=q); k = q*H**4/8/D(E, 0, t); return m, at, (.5, 1, 0), .8*k

CASES = {"clamped square plate, thickness span/40": plate(clamped, k=.00126532), "simply supported plate, span/40": plate(ss, k=.00406235), "simply supported plate, span/400": plate(ss, t=.01, q=-.01, k=.00406235),
  "simply supported plate, span/5 (thick)": plate(ss, t=.8, q=-50.0, k=.00490), "simply supported plate 4 x 8": plate(ss, b=8.0, k=.01013), "cantilever wall, in-plane shear": wall, "Cook's tapered panel": cook,
  "skew plate 45 deg, clamped": plate(clamped, skew=math.radians(45)), "Scordelis-Lo roof": roof, "pinched cylinder": cylinder, "pinched hemisphere with hole": hemisphere, "plate hotter on top": hot_plate, "plate warmed evenly": warm_plate, "sloping-plan wall, pressure": tee}

def one(arg):
    name, kind, n = arg; global ENG
    if "ENG" not in globals(): ENG = Engine()
    m, at, (a, b, c), exact = CASES[name](kind, n); node = at(a, b); row = dict(case=name, kind=kind, n=n, exact=exact)
    try:
        r = ENG.call("linear3d", m); d = {x["nodeId"]: [x[k] for k in ("ux","uy","uz","rx","ry","rz")] for x in r["displacements"]}; row["engine"] = d[node][c]; row["warnings"] = known_issues(r)
        st = {x["elementId"]: [x[k] for k in ("sigmaXx","sigmaYy","tauXy","mx","my","mxy")]+[x.get("qx"), x.get("qy")] for x in (r.get("quadStresses") or [])+(r.get("plateStresses") or [])}
    except EngineError as x: row["error"] = str(x)[:200]; d = st = None
    row["ops"] = {}
    if "hotter" in name or "warmed" in name: return row       # OpenSees' shells take no temperature load
    for p in PARTNER[kind]:
        def f():
            ShellModel.partner = p; o = ShellModel(m, 3); ops.constraints("Transformation"); R = o.solve_linear(); return R["disp"], o.shell_forces()
        try: u, s = isolated(f)
        except RuntimeError as x: row["ops"][p] = dict(error=str(x)[:100]); continue
        q = dict(value=u[node][c])
        if d:
            U = max(np.abs(np.array(list(u.values()))[:, :3]).max(), 1e-30); q["all displacements"] = float(max(np.abs(np.array(d[k])-u[k])[:3].max() for k in d)/U)
            t = next(iter(m[kind].values()))["thickness"]; A = np.array([st[e] for (_, e) in s if e in st], float); B = np.array([s[k] for k in s if k[1] in st]); 
            if len(A) == len(B) and len(A):
                A = A.copy(); A[:, :3] *= t; B[:, 3:6] *= -1; q["unit"] = [float(np.abs(B[:, :3]).max()), float(np.abs(B[:, 3:6]).max())]
                q["membrane"] = float(np.abs(A[:, :3]*0+A[:, :3]-B[:, :3]).max()/max(np.abs(B[:, :3]).max(), 1e-3*np.abs(B[:, 3:6]).max()/t, 1e-30)); q["bending"] = float(np.abs(A[:, 3:6]-B[:, 3:6]).max()/max(np.abs(B[:, 3:6]).max(), 1e-3*np.abs(B[:, :3]).max()*t, 1e-30))
        row["ops"][p] = q
    return row

if __name__ == "__main__":
    J = [(c, k, n) for c in CASES for k in PARTNER for n in ((4, 8, 16) if k == "quad9s" else (4, 8, 16, 32))]
    with Pool(4) as p: R = p.map(one, J, chunksize=1)
    json.dump(R, open("results/shells.json", "w"), indent=0)
    for c in CASES:
        print("\n"+c)
        for k in PARTNER:
            A = [r for r in R if r["case"] == c and r["kind"] == k]; ex = A[0]["exact"] or A[-1].get("engine") or 1; f = lambda v: "   -   " if v is None else f"{v/ex:7.4f}"
            print(f"  {k:13s} engine " + " ".join(f(r.get("engine")) for r in A)+"".join(f" | {p} "+" ".join(f(r["ops"][p].get("value")) for r in A)+f" (same mesh: displ. {max(r['ops'][p].get('all displacements', 9) for r in A[-1:]):.0e}, membrane {A[-1]['ops'][p].get('membrane', 9):.0e}, bending {A[-1]['ops'][p].get('bending', 9):.0e})" for p in A[0]["ops"]), A[-1].get("warnings"), ("REFUSED: "+next(r["error"] for r in A if "error" in r)) if any("error" in r for r in A) else "")
