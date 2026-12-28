"""Natural frequencies, mode shapes, effective masses and linear time histories against OpenSees.

Both programs use the consistent mass of a cubic beam, so the same mesh should give the same numbers. Two stated
differences are removed first: OpenSees takes a member's torsional inertia as rho*J*L (the engine rho*(Iy+Iz)*L), so J
is set to Iy+Iz here; and the engine lumps the mass of a member with any end release, OpenSees does not, so frames with
releases are also compared after refining."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, math, random, sys
import numpy as np
from multiprocessing import Pool
from kengine import Engine, EngineError, known_issues
from opsmodel import OpsModel
from isolate import isolated
from mesh import subdivide, strip
from cases_linear import *
from gen import random_model
import openseespy.opensees as ops

RHO = {"1": 7850.0, "2": 2500.0}; DK = {2: ("ux","uz","ry"), 3: ("ux","uy","uz","rx","ry","rz")}

def round_j(m):
    m = json.loads(json.dumps(m))
    for s in m["sections"].values():
        if "iy" in s: s["j"] = s["iy"]+s["iz"]
    return m

def ops_modes(m, ndm, k, rel="native"):
    def f():
        o = OpsModel(m, ndm, release=rel, densities=RHO); o.handler(); ops.numberer("Plain"); ops.system("FullGeneral")
        w = ops.eigen("-fullGenLapack", k); p = ops.modalProperties("-return")
        eff = {d: [abs(x) for x in p[f"partiMassRatios{d}"]] for d in (("MX","MY") if ndm == 2 else ("MX","MY","MZ"))}   # % of the free mass
        em = {d: p[f"partiMass{d}"] for d in eff}; pf = {d: p[f"partiFactor{d}"] for d in eff}
        em["gen"] = [max((abs(em[d][i]), abs(em[d][i])/pf[d][i]**2) for d in eff if pf[d][i])[1] if any(abs(em[d][i]) > 1e-9*max(p["totalMass"]) for d in eff) else float("nan") for i in range(k)]      # each mode's phi' M phi
        return [math.sqrt(max(x, 0)) for x in w], [{n: ops.nodeEigenvector(n, i+1) for n in o.xyz} for i in range(k)], em, p.get("totalMass")
    return isolated(f)

def mac(a, b, nt):
    """how alike two mode shapes are, 1 = the same"""
    N = sorted(b); x = np.array([a[n] for n in N]).ravel(); y = np.array([b[n] for n in N]).ravel()
    return float((x@y)**2/((x@x)*(y@y))) if (x@x)*(y@y) > 0 else 1.0

def modal(eng, m, ndm, k=6, rel="native"):
    r = eng.call(f"modal{ndm}d", dict(solver=strip(m), densities=RHO), numModes=k); k = len(r["modes"])
    w, sh, em, tot = ops_modes(m, ndm, k, rel); we = [x["omega"] for x in r["modes"]]
    es = [{d["nodeId"]: [d[q] for q in DK[ndm]] for d in x["displacements"]} for x in r["modes"]]
    out = dict(freq=[a/b-1 for a, b in zip(we, w)], hz=[x/2/math.pi for x in w], warnings=known_issues(r))
    lone = [i for i in range(k) if all(abs(w[i]/w[j]-1) > .02 for j in range(k) if j != i) and i < k-1]      # shapes of near-equal frequencies may mix
    out["mac"] = min([mac(es[i], sh[i], ndm) for i in lone], default=1.0)
    ax = "XY" if ndm == 2 else "XYZ"; T = r["totalMass"]; P = {a: inertia(m, ndm, a) for a in ax}; fr = fixed(m, ndm)
    ref = {a: [(sum(np.dot(np.where(fr[n], 0, P[a][n]), sh[i][n]) for n in fr))**2/em['gen'][i] for i in range(k)] for a in ax}       # OpenSees' own shapes, M r by hand
    out["effective mass"] = max([abs(r["modes"][i]["effectiveMass"+a]-ref[a][i])/T for i in lone for a in ax if ref[a][i] == ref[a][i]], default=0.0)
    out["effective mass, OpenSees' own"] = max([abs(r["modes"][i]["effectiveMass"+a]-em["M"+(a if ndm == 2 else a)][i])/T for i in lone for a in ax], default=0.0); return out

def fixed(m, ndm):
    def f(): o = OpsModel(m, ndm); return {n: [d+1 in ops.getFixedDOFs(n) if n in ops.getFixedNodes() else False for d in range(3 if ndm == 2 else 6)] for n in o.xyz}
    return isolated(f)

SPEC = [(0, 4.0), (.1, 10.0), (.5, 10.0), (1, 5.0), (2, 2.5), (4, .8), (10, .2)]       # a design spectrum in m/s2
def spectrum(eng, m, ndm, d="X", rule="CQC", xi=.05, k=6, tiny=1e-6):
    """Masses at the nodes only, so that both programs mean the same thing by a mode's participation"""
    rho = {q: tiny for q in RHO}; r0 = eng.call(f"modal{ndm}d", dict(solver=strip(m), densities=rho), numModes=k)
    r = eng.call(f"spectral{ndm}d", dict(solver=strip(m), modes=r0["modes"], densities=rho, direction=d, rule=rule, xi=xi, spectrum=dict(name="design", inG=False, points=[dict(period=a, sa=b) for a, b in SPEC])))
    k = len(r0["modes"])
    def f():
        o = OpsModel(m, ndm, densities=rho); o.handler(); ops.numberer("RCM"); ops.system("UmfPack"); lam = ops.eigen("-fullGenLapack", k); ops.modalProperties()
        ops.test("NormUnbalance", 1e-8, 10); ops.algorithm("Linear"); ops.integrator("LoadControl", 0.0); ops.analysis("Static", "-noWarnings"); D, F, B = [], [], []
        for i in range(k):
            ops.responseSpectrumAnalysis("XYZ".index(d)+1, "-Tn", *[float(a) for a, _ in SPEC], "-Sa", *[float(b) for _, b in SPEC], "-mode", i+1)
            D.append([ops.nodeDisp(n) for n in o.xyz]); F.append([o.member_forces(e) for e in o.seg])
        return [math.sqrt(x) for x in lam], np.array(D), F, list(o.xyz), list(o.seg)
    w, D, F, N, E = isolated(f); w = np.array(w); q = np.array([[1.0]*k]*k)
    if rule == "SRSS": q = np.eye(k)
    else: b = w[None, :]/w[:, None]; q = 8*xi**2*(1+b)*b**1.5/((1-b*b)**2+4*xi**2*b*(1+b)**2)
    comb = lambda A: np.sqrt(np.maximum(np.einsum("i...,ij,j...->...", A, q, A), 0)); u = comb(D); e = {x["nodeId"]: [abs(x[c]) for c in DK[ndm]] for x in r["displacements"]}
    K = [("nMax","n"),("vMax","v"),("mMax","m")] if ndm == 2 else [("nMax","n"),("vyMax","vy"),("vzMax","vz"),("mxMax","mx"),("myMax","my"),("mzMax","mz")]
    ef = {x["elementId"]: x for x in r["elementForces"]}; bars = {x["id"] for x in m["elements"].values() if x["type"] == "truss"}; err = {}
    for grp in (("n","v","vy","vz"), ("m","mx","my","mz")):
        a, b = [], []
        for j, el in enumerate(E):
            for big, s in K:
                if s in grp and (el not in bars or s == "n"): a.append(ef[el][big]); b.append(max(comb(np.array([F[i][j][s+z] for i in range(k)])) for z in ("Start","End")))
        if max(b, default=0) > 0: err["force" if "n" in grp else "moment"] = float(np.abs(np.array(a)-b).max()/max(b))
    sa = np.interp(2*np.pi/w, *zip(*SPEC)); base = comb(np.array([sa[i]*r0["modes"][i][f"effectiveMass{d}"] for i in range(k)]))
    return dict(displacement=float(np.abs(np.array([e[n] for n in N])-u).max()/u.max()), **err, base=float(abs(r["baseShear"]/base-1)) if base > 1e-9 else 0.0, umax=float(u.max()), warnings=known_issues(r))

def quake(n, dt, seed=1, amp=3.0):
    r = random.Random(seed); f = [(r.uniform(.5, 8), r.uniform(0, 6.28), r.uniform(.3, 1)) for _ in range(8)]
    return [0.0]+[amp*min(1, i*dt/1.0)*math.exp(-.15*i*dt)*sum(a*math.sin(2*math.pi*q*i*dt+p) for q, p, a in f)/3 for i in range(1, n+1)]

def inertia(m, ndm, d):
    """M r at each node for a unit ground acceleration along d: each member's consistent mass (cubic beam), plus nodal masses.
    Every node counts as moving with the ground, so what couples a free node to a support is included."""
    from opsmodel import local_axes_3d
    X = {n["id"]: np.array([n["x"], n["z"]] if ndm == 2 else [n["x"], n["y"], n["z"]], float) for n in m["nodes"].values()}; nd = 3 if ndm == 2 else 6
    P = {k: np.zeros(nd) for k in X}; g = np.eye(ndm)["XY".index(d) if ndm == 2 else "XYZ".index(d)]; line = {q["elementId"]: q["massPerLength"] for q in m.get("masses", {}).get("line", [])}
    for e in m["elements"].values():
        a, b = e["nodeI"], e["nodeJ"]; v = X[b]-X[a]; L = np.linalg.norm(v); c = v/L; mL = (RHO[str(e["materialId"])]*m["sections"][str(e["sectionId"])]["a"]/1000+line.get(e["id"], 0))*L
        for n, s in ((a, 1), (b, -1)):
            P[n][:ndm] += mL/2*g
            if e["type"] != "truss": P[n][ndm:] += s*mL*L/12*(np.cross(c, g) if ndm == 3 else np.array([c[0]*g[1]-c[1]*g[0]]))
    for q in m.get("masses", {}).get("nodal", []):
        a = q.get("mass", 0) or 0; f = [q.get(k) if q.get(k) is not None else a for k in (("massX","massZ") if ndm == 2 else ("massX","massY","massZ"))]; P[q["nodeId"]][:ndm] += np.array(f)*g
    return P

def history(eng, m, ndm, dt=0.01, n=600, xi=0.05, method="newmark", alpha=None, dirs=("X",), force=None, native=False):
    ag = {d: quake(n, dt, 7+i) for i, d in enumerate(dirs)} if force is None else {}
    inp = dict(solver=strip(m), densities=RHO, timeStep=dt, nSteps=n, method=method)
    if xi: inp["dampingXi"] = xi
    if alpha is not None: inp["alpha"] = alpha
    if ndm == 2 and ag: inp["groundAccel"], inp["groundDirection"] = ag[dirs[0]], dirs[0]
    elif ag:
        for d in dirs: inp[f"groundAccel{d}"] = ag[d]
    if force:
        node, comp, fn = force; keys = ("fx","fz","my") if ndm == 2 else ("fx","fy","fz","mx","my","mz")
        inp["forceHistory"] = [dict(time=i*dt, loads=[dict(nodeId=node, **{k: (fn(i*dt) if k == comp else 0.0) for k in keys})]) for i in range(n+1)]
    r = eng.call(f"timeHistory{ndm}d", inp)
    def f():
        o = OpsModel(m, ndm, densities=RHO); o.handler(); ops.numberer("RCM"); ops.system("UmfPack")
        if xi:
            w = [math.sqrt(x) for x in ops.eigen("-fullGenLapack", 2)]; ops.rayleigh(2*xi*w[0]*w[1]/(w[0]+w[1]), 0.0, 2*xi/(w[0]+w[1]), 0.0)
        t = [i*dt for i in range(n+1)]
        for i, d in enumerate(ag):
            ops.timeSeries("Path", 100+i, "-dt", dt, "-values", *ag[d], ag[d][-1], "-factor", 1.0)     # one value more: rounding of the last time would drop it
            if ndm == 2 and not native:      # OpenSees 3.8.0 counts a 2D beam's own ground inertia twice (findings.py), so its load is put in by hand
                ops.pattern("Plain", 100+i, 100+i); P = inertia(m, 2, d)
                for k, v in P.items(): ops.load(k, *[-x for x in v])
                continue
            ops.pattern("UniformExcitation", 100+i, {"X": 1, "Y": 2, "Z": 3}[d], "-accel", 100+i)
        if force:
            ops.timeSeries("Path", 200, "-dt", dt, "-values", *[fn(x) for x in t]); ops.pattern("Plain", 200, 200); ops.load(node, *[1.0 if k == comp else 0.0 for k in keys])
        ops.algorithm("Linear")
        ops.integrator("Newmark", .5, .25) if method == "newmark" else ops.integrator("HHT", 1+alpha)
        ops.analysis("Transient", "-noWarnings"); H = {k: [ops.nodeDisp(k)] for k in o.xyz}
        for i in range(n):
            assert ops.analyze(1, dt) == 0
            for k in H: H[k].append(ops.nodeDisp(k))
        return H
    H = isolated(f); nt = ndm; a = np.array([[h[q] for q in DK[ndm][:nt]] for h in r["nodeHistories"]]); b = np.array([[[x[q] for x in H[h["nodeId"]]] for q in range(nt)] for h in r["nodeHistories"]])
    c = min(a.shape[2], b.shape[2]); d = np.abs(a[:, :, :c]-b[:, :, :c]).max(); pk = np.array([[abs(p[q]) for q in DK[ndm][:nt]] for p in sorted(r["peakDisplacements"], key=lambda p: p["nodeId"])]).max()
    return dict(history=float(d/np.abs(b).max()), peak=float(abs(pk/np.abs(b).max()-1)), umax=float(np.abs(b).max()), warnings=known_issues(r))

def steel(m):
    for e in m["elements"].values(): e["materialId"] = 1
    return m

def cases():
    c = {}
    c["2D cantilever, 1 member"] = (2, model2({1:(0,0),2:(0,4)}, [(1,2,"A")], {1:"fixed"}, []))
    c["2D portal with floor masses"] = (2, model2({1:(0,0),2:(0,4),3:(6,4),4:(6,0),5:(0,8),6:(6,8)}, [(1,2,"B"),(2,3,"B"),(3,4,"B"),(2,5,"A"),(5,6,"B"),(6,3,"A")], {1:"fixed",4:"pinned"}, [], masses=dict(nodal=[dict(nodeId=2,mass=5.0),dict(nodeId=3,mass=5.0),dict(nodeId=5,mass=4.0,massZ=0.0,iy=0.5),dict(nodeId=6,mass=4.0)], line=[dict(elementId=2,massPerLength=1.5)])))
    c["2D truss"] = (2, model2({i+1:(1.5*i, 0 if i % 2 == 0 else 2.0) for i in range(9)}, [(i+1,i+2,"brace",dict(type="truss")) for i in range(8)]+[(i+1,i+3,"brace",dict(type="truss")) for i in range(7)], {1:"pinned",9:"rollerX"}, []))
    b = building(2, 1, 3, braces=True); b["loads"] = []; b["masses"] = dict(nodal=[dict(nodeId=k, mass=6.0, izz=2.0) for k in range(7, 25)])
    c["3D braced building with floor masses"] = (3, round_j(b))
    b = building(2, 1, 2, braces=False); b["loads"] = []; b["elements"]["1"]["rollAngle"] = 30.0; c["3D unbraced building"] = (3, round_j(b))
    c["3D skew cantilever, 1 member"] = (3, round_j(model3({1:(0,0,0),2:(2,1.5,3)}, [(1,2,"B")], {1:"111111"}, [])))
    b = building(1, 1, 2, braces=False, pin_beams=True); b["loads"] = []; c["3D building with pinned beams"] = (3, round_j(b))
    return c

def rnd(arg):
    seed, ndm = arg; global ENG
    if "ENG" not in globals(): ENG = Engine()
    m = round_j(random_model(seed, ndm, trusses=False, constraints=False, loads=False, shear=0, inclined=False)); r = random.Random(seed)
    for e in m["elements"].values():
        for k in list(e):
            if "elease" in k or "inge" in k: e.pop(k)
    for s in m["supports"].values():
        for k in ("dx","dy","dz","drx","dry","drz"): s.pop(k, None)
    if r.random() < .6: m["masses"] = dict(nodal=[dict(nodeId=n["id"], mass=r.uniform(.1, 8)) for n in m["nodes"].values() if r.random() < .5])
    m["loads"] = []; row = dict(seed=seed, dim=ndm, members=len(m["elements"]))
    try: row.update(modal(ENG, m, ndm))
    except (EngineError, RuntimeError, AssertionError) as x: row["error"] = str(x)[:160]; return row
    if seed % 3 == 0:
        try: row["th"] = history(ENG, m, ndm, n=300, dirs=("X",) if ndm == 2 else ("X","Y"), xi=r.choice([0, .02, .05]), **(dict(method="hht", alpha=-.1) if seed % 2 else {}))
        except (EngineError, RuntimeError, AssertionError) as x: row["th_error"] = str(x)[:160]
    return row

if __name__ == "__main__":
    eng = Engine(); out = {}
    for name, (ndm, m) in cases().items():
        a = modal(eng, m, ndm); q = strip(subdivide(m, 4, ndm)); b = modal(eng, q, ndm); out[name] = dict(same_mesh=a, refined=b)
        print(f"{name:40s} frequencies {max(map(abs, a['freq'])):.1e} shapes {1-a['mac']:.0e} effective mass {a['effective mass']:.1e} | 4 pieces: {max(map(abs, b['freq'])):.1e} {1-b['mac']:.0e} {b['effective mass']:.1e} | Hz {[round(x, 2) for x in a['hz'][:4]]}", a["warnings"])
    c = cases(); K = [("quake X, 5 % damping", dict()), ("quake X, undamped", dict(xi=0)), ("HHT alpha -0.1", dict(method="hht", alpha=-.1)), ("HHT alpha -0.3", dict(method="hht", alpha=-.3))]
    for name in ("2D portal with floor masses", "2D truss", "3D braced building with floor masses", "3D unbraced building"):
        ndm, m = c[name]; L = K + [("vertical quake", dict(dirs=("Y",) if ndm == 2 else ("Z",))), ("harmonic force", dict(force=(3 if ndm == 2 else 10, "fx", lambda t: 10*math.sin(12*t))))] + ([("quake X and Y", dict(dirs=("X","Y")))] if ndm == 3 else [])
        if name == "2D truss": L = [L[1]]
        for lab, kw in L:
            try: h = history(eng, m, ndm, **kw); out[f"{name}: {lab}"] = h; print(f"{name:40s} {lab:24s} whole history {h['history']:.1e}  peak {h['peak']:.1e}  (largest {h['umax']*1000:.1f} mm)", h["warnings"])
            except (EngineError, RuntimeError) as x: print(name, lab, str(x)[:200])
    for name in ("2D portal with floor masses", "3D braced building with floor masses", "3D unbraced building"):
        ndm, m = c[name]; m = json.loads(json.dumps(m))
        if name == "3D unbraced building": m["masses"] = dict(nodal=[dict(nodeId=n["id"], mass=3.0+n["id"]%3, izz=.4) for n in m["nodes"].values() if n["z"] > 0])
        m.setdefault("masses", {}).pop("line", None)
        for rule in ("SRSS", "CQC"):
            for q in ("XY" if ndm == 2 else "XYZ"):
                h = spectrum(eng, m, ndm, q, rule); out[f"{name}: spectrum {rule} {q}"] = h; print(f"{name:40s} spectrum {rule} {q}  " + "  ".join(f"{a} {b:.1e}" for a, b in h.items() if a != "warnings"), h["warnings"])
    N = int(sys.argv[1]) if len(sys.argv) > 1 else 200
    with Pool(4) as p: R = p.map(rnd, [(s, d) for d in (2, 3) for s in range(1, N+1)], chunksize=5)
    json.dump(dict(cases=out, random=R), open("results/dynamic.json", "w"))
    for d in (2, 3):
        A = [r for r in R if r["dim"] == d]; F = [r for r in A if "freq" in r]; H = [r for r in A if "th" in r]; g = lambda r: max(map(abs, r["freq"]), default=0)
        print(f"{d}D random: {len(A)} frames, frequencies compared {len(F)}: worst {max(map(g, F)):.1e}, above 1e-6: {sum(g(r) > 1e-6 for r in F)}; shapes worst {max(1-r['mac'] for r in F):.0e}; effective mass worst {max(r['effective mass'] for r in F):.1e} (OpenSees' own figure: {max(r["effective mass, OpenSees' own"] for r in F):.1e}); histories {len(H)}: worst {max(r['th']['history'] for r in H):.1e}")
        for r in sorted(F, key=g)[::-1][:5]: print("    ", r["seed"], r["members"], [f"{x:.0e}" for x in r["freq"]], [round(x, 2) for x in r["hz"]], r["warnings"])
        for r in sorted(F, key=lambda r: r["mac"])[:4]: print("     shape", r["seed"], r["mac"], [round(x, 3) for x in r["hz"]], f"{r['effective mass']:.1e}")
        for r in sorted(H, key=lambda r: -r["th"]["history"])[:4]: print("     history", r["seed"], r["th"])
        print("     errors:", __import__("collections").Counter(r.get("error", r.get("th_error", ""))[:110] for r in A).most_common(6))
