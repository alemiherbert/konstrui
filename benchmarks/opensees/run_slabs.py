"""Slabs and walls joined to frames, and plates that vibrate or buckle: engine against OpenSees and textbook formulas."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, math, sys
import numpy as np
from kengine import Engine, EngineError, known_issues
from shells import ShellModel, panel, nodal_share
from opsmodel import engine_results
from isolate import isolated
from cases_linear import *
import openseespy.opensees as ops
eng = Engine(); OUT = []
def add(name, note, warnings=(), **e): OUT.append(dict(name=name, note=note, warnings=list(warnings), **e)); print(f"{name:62s} "+"  ".join(f"{k} {v:.1e}" for k, v in e.items()), note, list(warnings) or "", flush=True)

def slab_building(kind, n=4):
    """two bays by one, 6 x 5 m, slab 200 mm on beams and columns, a core wall on one side, gravity and wind"""
    X = [0.0, 6.0, 12.0]; Y = [0.0, 5.0]; H = 3.5; N, E, W = {}, [], []; tag = {}
    def nd(x, y, z):
        k = (round(x, 6), round(y, 6), round(z, 6))
        if k not in tag: tag[k] = len(tag)+1; N[tag[k]] = k
        return tag[k]
    for x in X:
        for y in Y:
            for i in range(2): E.append((nd(x, y, H*i/2), nd(x, y, H*(i+1)/2), "C", dict(mat=2)))
    for y in Y:
        for b in range(2):
            for i in range(n): E.append((nd(X[b]+6*i/n, y, H), nd(X[b]+6*(i+1)/n, y, H), "B"))
    for x in X[1:]:
        for i in range(n): E.append((nd(x, 5*i/n, H), nd(x, 5*(i+1)/n, H), "B"))
    m = model3(N, [], {}, []); q = 2 if kind == "quad9s" else 1; S = []
    for b in range(2):
        for i in range(n):
            for j in range(n):
                p = lambda a, c: nd(X[b]+6*(i+a)/n, 5*(j+c)/n, H); S.append([p(0,0), p(1,0), p(1,1), p(0,1)])
    for i in range(n):
        for j in range(n): p = lambda a, c: nd(0.0, 5*(i+a)/n, H*(j+c)/n); W.append([p(0,0), p(1,0), p(1,1), p(0,1)])
    E = [e for e in E if not (e[2] == "C" and N[e[0]][0] == 0.0)]      # the wall takes the place of the two end columns
    m = model3(N, E, {k: "111111" for k, c in N.items() if c[2] == 0.0}, [nodal(tag[(12.0, 0.0, H)], 0, 60, 0), nodal(tag[(12.0, 5.0, H)], 25, 0, 0)]); m[kind] = {}; e = 0
    for L, w in ((S, 0), (W, 1)):
        for c in L:
            for t in ([c] if kind != "plates" else [[c[0], c[1], c[2]], [c[0], c[2], c[3]]]):
                e += 1; m[kind][str(e)] = dict(id=e, nodes=t, materialId=2, thickness=.2)
                if not w: m["loads"].append(dict(type={"quads": "quadPressure", "plates": "pressure", "curvedShells": "curvedShellPressure"}[kind], data=dict(elementId=e, pressure=-9.0)))
    return m, tag[(6.0, 2.5, H)], tag[(12.0, 5.0, H)]

def mixed():
    for kind, partner in (("quads", "ShellMITC4"), ("quads", "ShellDKGQ"), ("curvedShells", "ShellMITC4"), ("plates", None)):
        for n in (4, 8, 16):
            m, mid, top = slab_building(kind, n); r = eng.call("linear3d", m); a = engine_results(r, 3)
            def f(): ShellModel.partner = partner; o = ShellModel(m, 3); return o.solve_linear()
            b = isolated(f); k = list(b["disp"]); D = lambda s, i: np.array([s["disp"][q][i:i+3] for q in k]); F = lambda s, q: np.array([[s["forces"][e][x] for x in q] for e in b["forces"]]); R = lambda s: np.array([s["reac"][q][:3] for q in b["reac"]]); err = lambda x, y: float(np.abs(x-y).max()/np.abs(y).max())
            add(f"slab, wall and frame: {kind} / {partner or 'ShellDKGT'}, {n} x {n} a bay", f"slab middle {a['disp'][mid][2]*1000:.3f} / {b['disp'][mid][2]*1000:.3f} mm, corner sway {a['disp'][top][1]*1000:.3f} / {b['disp'][top][1]*1000:.3f} mm", known_issues(r), movements=err(D(a, 0), D(b, 0)), reactions=err(R(a), R(b)), beam_moments=err(F(a, ("myStart","myEnd","mzStart","mzEnd")), F(b, ("myStart","myEnd","mzStart","mzEnd"))))

def plate_modes():
    a, b, t, E, nu, rho = 4.0, 3.0, .1, 30000.0, .3, 2500.0; D = E*1000*t**3/12/(1-nu**2); f = sorted(math.pi/2*(i*i/a/a+j*j/b/b)*math.sqrt(D/(rho/1000*t)) for i in range(1, 5) for j in range(1, 5))[:5]
    sup = lambda x, y, p: "111111" if x in (0, 1) and y in (0, 1) else "111100" if x in (0, 1) else "111010" if y in (0, 1) else None
    for kind in ("quads", "plates", "quad9s", "curvedShells"):
        for n in ((8, 16) if kind == "quad9s" else (16, 32)):
            m, at = panel(kind, n, n, lambda x, y: (a*x, b*y, 0), sup, E, nu, t)
            r = eng.call("modal3d", dict(solver=m, densities={"1": rho}), numModes=5); g = [x["frequency"] for x in r["modes"]]
            def o(): ShellModel.partner = None; q = ShellModel(m, 3, densities={"1": rho}); ops.constraints("Plain"); ops.numberer("RCM"); ops.system("UmfPack"); return [math.sqrt(x)/2/math.pi for x in ops.eigen(5)]
            h = isolated(o); add(f"frequencies of a simply supported plate, {kind} {n} x {n}", f"Hz {[round(x, 3) for x in g]} / OpenSees {[round(x, 3) for x in h]} / exact {[round(x, 3) for x in f]}", known_issues(r), against_OpenSees=max(abs(x/y-1) for x, y in zip(g, h)), against_formula=max(abs(x/y-1) for x, y in zip(g, f)))

def plate_buckling():
    a, t, E, nu = 2.0, .02, 200000.0, .3; D = E*1000*t**3/12/(1-nu**2); exact = 4*math.pi**2*D/a**2       # kN/m, square plate pressed on two sides, all sides simply supported
    def sup(x, y, p):
        s = ["0"]*6; s[2] = "1" if x in (0, 1) or y in (0, 1) else "0"
        if x == 0: s[0] = "1"
        if y == 0: s[1] = "1"
        if x in (0, 1): s[3] = "1"
        if y in (0, 1): s[4] = "1"
        return "".join(s) if "1" in s else None
    for kind in ("quads", "plates", "quad9s", "curvedShells"):
        for n in ((4, 8) if kind == "quad9s" else (8, 16, 24)):
            m, at = panel(kind, n, n, lambda x, y: (a*x, a*y, 0), sup, E, nu, t, edge=("right", -1.0, 0.0))
            try: r = eng.call("buckling3d", m, numModes=2)
            except EngineError as x: add(f"buckling of a square plate, {kind} {n} x {n}", "refused: "+str(x)[:200]); continue
            v = r["modes"][0]["loadFactor"]; add(f"buckling of a square plate, {kind} {n} x {n}", f"{v:.1f} / formula {exact:.1f} kN/m", known_issues(r), against_formula=abs(v/exact-1))

if __name__ == "__main__":
    for f in (mixed, plate_modes, plate_buckling): f()
    json.dump(OUT, open("results/slabs.json", "w"), indent=0)
