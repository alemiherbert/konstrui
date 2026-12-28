"""The remaining analyses: force diagrams, load cases and combinations, influence lines, moving loads, tension-only bracing
and gaps, cables, foundations, soil springs, construction stages, steady vibration, constraints and the approximate
nonlinear material analysis. Each is set against OpenSees doing the same job another way."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, math, sys, traceback
import numpy as np
from kengine import Engine, EngineError, known_issues
from opsmodel import OpsModel, engine_results
from isolate import isolated
from mesh import subdivide, strip
from cases_linear import *
import openseespy.opensees as ops
RHO = {"1": 7850.0, "2": 2500.0}; OUT = []; eng = Engine()
def rel(a, b): a, b = np.array(a, float), np.array(b, float); return float(np.abs(a-b).max()/max(np.abs(b).max(), 1e-30))
def add(name, err, note="", warnings=()): OUT.append(dict(name=name, error=err, note=note, warnings=list(warnings))); print(f"{name:66s} {err if isinstance(err, str) else f'{err:.1e}'}  {note}  {list(warnings) or ''}", flush=True)
def lin(m, ndm): return isolated(lambda: OpsModel(m, ndm, release="hinge", loads="split").solve_linear())

def diagrams():
    n = 10
    for ndm, m in ((2, model2({1:(0,0),2:(0,4),3:(6,5),4:(12,4),5:(12,0)}, [(1,2,"B"),(2,3,"A"),(3,4,"A",dict(hingeStart=True)),(4,5,"B")], {1:"fixed",5:"pinned"}, [udl2(2, -20), udl2(3, -35), pt2(1, 1.2, 25), pt2(2, 2.0, -40), nodal2(2, 15)])), (3, building(2, 1, 2))):
        r = eng.call(f"linear{ndm}d", m); g = eng.call(f"diagrams{ndm}d", dict(input=m, results=r) if ndm == 2 else r); q = subdivide(m, n, ndm); o = lin(strip(q), ndm)
        kinds = (("moment","m"),("shear","v"),("axial","n")) if ndm == 2 else (("momentY","my"),("momentZ","mz"),("shearY","vy"),("shearZ","vz"),("axial","n"),("torsion","mx"))
        for big, s in kinds:
            A, B = [], []
            for d in g[big]:
                P = d["points"]; seg = q["_seg"][d["elementId"]]
                if m["elements"][str(d["elementId"])]["type"] == "truss": continue
                for k in range(1, n):
                    left = [p["value"] for p in P if abs(p["t"]-k/n) < 1e-9]
                    if left: A.append(left[0]); B.append(o["forces"][seg[k-1]][s+"End"])
            add(f"{ndm}D force diagram inside members, {big}", rel(A, B), f"{len(A)} points")

def cases_and_combinations():
    m = building(2, 2, 2); L = [dict(name="Dead", loads=[l for l in m["loads"] if l["type"] != "nodal"]), dict(name="Wind", loads=[l for l in m["loads"] if l["type"] == "nodal"])]; C = [dict(name="C1", factors={"Dead": 1.35, "Wind": 1.5}), dict(name="C2", factors={"Dead": .9, "Wind": -1.5})]
    r = eng.call("multiCase3d", dict(solver=dict(m, loads=[]), loadCases=L, combinations=C)); from run_large import scale; worst = 0; F = []
    for c, d in zip(C, r["combinationResults"]):
        q = json.loads(json.dumps(m)); q["loads"] = [x for l in L for x in scale(dict(m, loads=l["loads"]), c["factors"][l["name"]])["loads"]]; o = lin(q, 3); e = engine_results(d["results"], 3); F.append(o)
        worst = max(worst, rel([e["disp"][k] for k in o["disp"]], list(o["disp"].values())), rel([e["forces"][k][s] for k in o["forces"] for s in o["forces"][k]], [v for f in o["forces"].values() for v in f.values()]))
    add("load cases and combinations, 3D building", worst, "2 cases, 2 combinations")

def beam3(n=1, L=(6, 8, 5)):
    N = {1: (0, 0)}; E = []; x = 0; S = {1: "pinned"}
    for l in L:
        for i in range(n): x += l/n; N[len(N)+1] = (x, 0); E.append((len(N)-1, len(N), "A"))
        S[len(N)] = "rollerX"
    return model2(N, E, S, [])
def influence():
    m = beam3(); pts = [(e, t/10) for e in (1, 2, 3) for t in range(1, 10)]
    for qty, tgt in (("Rz", dict(targetNodeId=2)), ("M", dict(targetElementId=2, targetPosition=.5)), ("V", dict(targetElementId=1, targetPosition=.25))):
        r = eng.call("influenceLine2d", dict(solver=m, quantity=qty, nPointsPerElement=10, **tgt)); A, B = [], []
        for p in r["points"]:
            if not .05 < p["t"] < .95: continue
            q = json.loads(json.dumps(m)); L = [6, 8, 5][p["elementId"]-1]; q["loads"] = [pt2(p["elementId"], p["t"]*L, -1.0)]
            if qty == "Rz": B.append(lin(q, 2)["reac"][2][1])
            else:
                if p["elementId"] == tgt["targetElementId"] and abs(p["t"]-tgt["targetPosition"]) < 1e-9: continue
                nn = 8; w = subdivide(q, nn, 2); k = round(tgt["targetPosition"]*nn); B.append(lin(strip(w), 2)["forces"][w["_seg"][tgt["targetElementId"]][k-1]]["mEnd" if qty == "M" else "vEnd"])
            A.append(p["value"])
        add(f"influence line, {qty} on a three-span beam", rel(A, B), f"{len(A)} load positions", known_issues(r))

def moving():
    m = beam3(); train = dict(name="lorry", axles=[dict(offset=0.0, weight=60.0), dict(offset=3.0, weight=100.0), dict(offset=4.2, weight=100.0)]); step = .25
    r = eng.call("movingLoads2d", dict(solver=m, train=train, step=step)); env = {e: [0, 0] for e in (1, 2, 3)}; ends = [0, 6, 14, 19]; n = int((19+4.2)/step)+1
    def f():
        for i in range(n+1):
            x0 = -4.2+i*step; q = json.loads(json.dumps(m)); q["loads"] = []
            for a in train["axles"]:
                x = x0+a["offset"]
                for e in (1, 2, 3):
                    if ends[e-1] < x < ends[e]: q["loads"].append(pt2(e, x-ends[e-1], -a["weight"]))
            if not q["loads"]: continue
            o = isolated(lambda: OpsModel(q, 2, release="hinge", loads="split").solve_linear())
            for e in (1, 2, 3):
                g = o["forces"][e]; L = ends[e]-ends[e-1]; P = [(l["data"]["a"], l["data"]["p"]) for l in q["loads"] if l["data"]["elementId"] == e]
                for x in [0, L]+[p[0] for p in P]: M = g["mStart"]-g["vStart"]*x-sum(p*(x-a) for a, p in P if a < x); env[e] = [min(env[e][0], M), max(env[e][1], M)]
    f(); A = [r["elements"][str(e)][k] for e in env for k in ("mMaxNeg","mMaxPos")]; B = [v for e in env for v in env[e]]
    add("lorry crossing a three-span beam, largest moments", rel(A, B), f"{r['numPositions']} positions", known_issues(r))

def contact():
    # X-braced frame whose braces work in tension only
    m = model3({1:(0,0,0),2:(5,0,0),3:(5,0,4),4:(0,0,4),5:(0,0,8),6:(5,0,8)}, [(1,4,"C"),(2,3,"C"),(4,3,"B"),(4,5,"C"),(3,6,"C"),(5,6,"B")]+[(a, b, "brace", dict(type="truss")) for a, b in ((1,3),(2,4),(4,6),(3,5))], {1:"111000",2:"111000",3:"010000",4:"010000",5:"010000",6:"010000"}, [nodal(4, 40, 0, -100), nodal(5, 60, 0, -80), nodal(6, 0, 0, -90)])
    for k in (1, 2): m["supports"][str(k)]["rrz"] = True
    braces = [e["id"] for e in m["elements"].values() if e["type"] == "truss"]; r = eng.call("contact3d", dict(solver=m, elementBehaviors={str(e): "tension_only" for e in braces})); a = engine_results(r["results"], 3)
    class T(OpsModel):
        def add_member(self, el):
            if el["type"] != "truss": return super().add_member(el)
            i, j = el["nodeI"], el["nodeJ"]; e = self.new_ele(); E = self.E[el["materialId"]]; A = self.sec[el["sectionId"]]["a"]; self.mat += 1; ops.uniaxialMaterial("Elastic", self.mat, E, 0.0, E*1e-12); ops.element("Truss", e, i, j, A, self.mat); self.seg[el["id"]] = dict(kind="truss", eles=[e], L=1, R=None)
    o = isolated(lambda: T(m, 3).solve_nonlinear(steps=1, tol=1e-12)); add("bracing that works in tension only", max(rel([a["disp"][k] for k in o["disp"]], list(o["disp"].values())), rel([a["forces"][b]["nStart"] for b in braces], [o["forces"][b]["nStart"] for b in braces])), f"slack: {[x['elementId'] for x in r['elementStatus'] if x['status'] == 'inactive']}", known_issues(r)+known_issues(r["results"]))
    # a beam that comes to rest on a second support after 4 mm
    m = model3({1:(0,0,0),2:(3,0,0),3:(6,0,0),4:(6,0,-1)}, [(1,2,"A"),(2,3,"A")], {1:"111111",4:"111111"}, [nodal(3, 0, 0, -30), nodal(2, 0, 0, -10)]); K = 5e5; gap = .004
    r = eng.call("contact3d", dict(solver=m, gapElements=[dict(id=1, nodeI=4, nodeJ=3, direction=2, initialGap=gap, stiffness=K)])); a = engine_results(r["results"], 3)
    class G(OpsModel):
        def shells(self): self.mat += 1; ops.uniaxialMaterial("ElasticPPGap", self.mat, K, -1e9, -gap, 0.0); ops.element("zeroLength", self.new_ele(), self.held(), 3, "-mat", self.mat, "-dir", 3)
        def held(self): n = self.new_node(self.coords(3)); ops.fix(n, *[1]*6); return n
    o = isolated(lambda: G(m, 3).solve_nonlinear(steps=1, tol=1e-12)); add("beam landing on a stop after a 4 mm gap", rel([a["disp"][k] for k in (2, 3)], [o["disp"][k] for k in (2, 3)]), f"gap {[(g['status'], round(g['force'], 3)) for g in r['gapStatus']]}", known_issues(r)+known_issues(r["results"]))
    # a beam on three props that can only push: one of them lifts off
    m = model3({**{i+1: (3.0*i, 0, 0) for i in range(5)}, 11: (0, 0, -1), 13: (6, 0, -1), 15: (12, 0, -1)}, [(i+1, i+2, "A") for i in range(4)]+[(a, a+10, "brace", dict(type="truss")) for a in (1, 3, 5)], {1:"110100",3:"010000",5:"010000",11:"111000",13:"111000",15:"111000"}, [nodal(4, 0, 0, -50), nodal(5, 0, 0, -20)]); props = [5, 6, 7]
    r = eng.call("contact3d", dict(solver=m, elementBehaviors={str(e): "compression_only" for e in props})); a = engine_results(r["results"], 3)
    class C(OpsModel):
        def add_member(self, el):
            if el["type"] != "truss": return super().add_member(el)
            i, j = el["nodeI"], el["nodeJ"]; e = self.new_ele(); E = self.E[el["materialId"]]; A = self.sec[el["sectionId"]]["a"]; self.mat += 1; ops.uniaxialMaterial("Elastic", self.mat, E*1e-12, 0.0, E); ops.element("Truss", e, i, j, A, self.mat); self.seg[el["id"]] = dict(kind="truss", eles=[e], L=1, R=None)
    o = isolated(lambda: C(m, 3).solve_nonlinear(steps=1, tol=1e-12)); add("beam lifting off a prop that can only push", rel([a["disp"][k] for k in (1,2,3,4,5)], [o["disp"][k] for k in (1,2,3,4,5)]), f"prop forces {[round(o['forces'][p]['nStart'], 2) for p in props]}", known_issues(r)+known_issues(r["results"]))

def cables():
    # a guyed mast: 30 m high, four sagging guys, wind at the top. OpenSees gets exact catenary cables of the same unstressed length
    H, R, A, E = 30.0, 20.0, 6e-4, 1.6e5; w = 7850*A/1000*9.81; G = [(R, 0), (0, R), (-R, 0), (0, -R)]
    for T0, wind in ((40.0, 15.0), (12.0, 15.0), (12.0, 40.0)):
        m = model3({1: (0,0,0), 2: (0,0,H/2), 3: (0,0,H), **{4+i: (x, y, 0) for i, (x, y) in enumerate(G)}}, [(1,2,"C"),(2,3,"C")]+[(4+i, 3, "brace", dict(type="cable", mat=2)) for i in range(4)], {1: "111001", **{4+i: "111000" for i in range(4)}}, [nodal(3, wind, 0, 0)])
        m["sections"]["4"].update(a=A); m["materials"]["2"] = dict(id=2, e=E, nu=.3)
        r = eng.call("cable3d", dict(solver=m, densities={"2": 7850.0}, pretension={str(3+i): T0 for i in range(4)}), maxIter=300, tolerance=1e-10); a = {d["nodeId"]: [d["ux"], d["uy"], d["uz"]] for d in r["results"]["displacements"]}; c = {x["elementId"]: x for x in r["cableForces"]}
        def f(linear=False):
            ops.wipe(); ops.model("basic", "-ndm", 3, "-ndf", 6); s = m["sections"]["3"]
            for i, z in ((1, 0.0), (2, H/2), (3, H)): ops.node(i, 0.0, 0.0, z)
            ops.fix(1, 1, 1, 1, 0, 0, 1); ops.geomTransf("Linear", 1, 1.0, 0.0, 0.0)
            for i in (1, 2): ops.element("elasticBeamColumn", i, i, i+1, s["a"], 2e8, 2e8/2.6, s["j"], s["iy"], s["iz"], 1)
            ops.model("basic", "-ndm", 3, "-ndf", 3); ops.node(30, 0.0, 0.0, H)
            for i, (x, y) in enumerate(G): ops.node(4+i, x, y, 0.0); ops.fix(4+i, 1, 1, 1); ops.element("CatenaryCable", 3+i, 4+i, 30, w, E*1000, A, c[3+i]["unstretchedLength"], 0.0, 0.0, 0.0, 1e-10, 200, 0)
            ops.equalDOF(3, 30, 1, 2, 3); ops.timeSeries("Linear", 1); ops.pattern("Plain", 1, 1); ops.eleLoad("-ele", 3, 4, 5, 6, "-type", "-beamUniform", 0.0, 0.0, -w)
            ops.constraints("Transformation"); ops.numberer("RCM"); ops.system("FullGeneral"); ops.test("NormDispIncr", 1e-9, 200); ops.algorithm("Newton"); ops.integrator("LoadControl", .1); ops.analysis("Static", "-noWarnings")
            if ops.analyze(10): return None
            ops.loadConst("-time", 0.0); u0 = [ops.nodeDisp(3, k) for k in (1, 2, 3)]; ops.timeSeries("Linear", 2); ops.pattern("Plain", 2, 2); ops.load(3, wind, 0.0, 0.0, 0.0, 0.0, 0.0)
            if ops.analyze(10): return None
            T = []
            for i in range(4): F = np.array(ops.eleForce(3+i)); T.append((np.linalg.norm(F[:3])+np.linalg.norm(F[3:6]))/2)      # the engine gives one tension per cable
            return [ops.nodeDisp(3, k) for k in (1, 2, 3)], T, u0
        o = isolated(f)
        if o is None: add(f"guyed mast, guys at {T0:.0f} kN, wind {wind:.0f} kN", "OpenSees did not converge"); continue
        add(f"guyed mast, guys at {T0:.0f} kN, wind {wind:.0f} kN", max(rel([c[3+i]["tension"] for i in range(4)], o[1]), rel(a[3], o[0])), f"top {a[3][0]*1000:.2f} mm, OpenSees {o[0][0]*1000:.2f}; tensions {[round(c[3+i]['tension'], 2) for i in range(4)]} / {[round(float(t), 2) for t in o[1]]}", known_issues(r)+known_issues(r["results"]))

def foundations():
    # beam on an elastic bed, against closely spaced springs in OpenSees and Hetenyi's infinite beam
    L, kf, P = 20.0, 8000.0, 100.0; EI = 2e8*S["A"]["iy"]; lam = (kf/4/EI)**.25; exact = P*lam/2/kf
    for n in (10, 40):
        m = model2({i+1: (L*i/n, 0) for i in range(n+1)}, [(i+1, i+2, "A") for i in range(n)], {1: "rollerZ"}, [nodal2(n//2+1, 0, -P)]); r = eng.call("winkler2d", dict(solver=m, foundationSprings=[dict(elementId=i+1, kf=kf) for i in range(n)])); a = {d["nodeId"]: d["uz"] for d in r["displacements"]}
        def f():
            N = 400; ops.wipe(); ops.model("basic", "-ndm", 2, "-ndf", 3); ops.geomTransf("Linear", 1); ops.uniaxialMaterial("Elastic", 1, kf*L/N); ops.uniaxialMaterial("Elastic", 2, kf*L/N/2)
            for i in range(N+1): ops.node(i+1, L*i/N, 0.0); ops.node(1000+i, L*i/N, 0.0); ops.fix(1000+i, 1, 1, 1); ops.element("zeroLength", 1000+i, 1000+i, i+1, "-mat", 2 if i in (0, N) else 1, "-dir", 2)
            for i in range(N): ops.element("elasticBeamColumn", i+1, i+1, i+2, S["A"]["a"], 2e8, S["A"]["iy"], 1)
            ops.fix(1, 1, 0, 0); ops.timeSeries("Linear", 1); ops.pattern("Plain", 1, 1); ops.load(N//2+1, 0.0, -P, 0.0); ops.system("BandGeneral"); ops.numberer("RCM"); ops.constraints("Plain"); ops.integrator("LoadControl", 1.0); ops.algorithm("Linear"); ops.analysis("Static"); ops.analyze(1)
            return [ops.nodeDisp(1+i*N//n, 2) for i in range(n+1)]
        b = isolated(f); add(f"beam on an elastic bed, {n} members", rel([a[i+1] for i in range(n+1)], b), f"middle {a[n//2+1]*1000:.4f} mm, OpenSees {b[n//2]*1000:.4f}, infinite beam {-exact*1000:.4f}", known_issues(r))
    # pile with nonlinear soil springs given as curves
    n, L = 10, 10.0; m = model2({i+1: (0, -L*i/n) for i in range(n+1)}, [(i+1, i+2, "B") for i in range(n)], {n+1: "rollerX"}, [nodal2(1, 60, 0)]); C = [[0.0, 0.0], [.002, 20.0], [.01, 45.0], [.05, 60.0]]
    r = eng.call("ssi2d", dict(solver=m, soilSprings=[dict(nodeId=i+1, direction=0, tributaryLength=1.0, curve=dict(type="custom", points=C)) for i in range(n+1)], maxIter=500, tolerance=1e-10)); a = {d["nodeId"]: d["ux"] for d in r["results"]["displacements"]}
    class P2(OpsModel):
        def shells(self):
            for i in range(n+1): g = self.new_node(self.coords(i+1)); ops.fix(g, 1, 1, 1); self.mat += 1; ops.uniaxialMaterial("ElasticMultiLinear", self.mat, "-strain", *[-p[0] for p in C[:0:-1]], *[p[0] for p in C], "-stress", *[-p[1] for p in C[:0:-1]], *[p[1] for p in C]); ops.element("zeroLength", self.new_ele(), g, i+1, "-mat", self.mat, "-dir", 1)
    o = isolated(lambda: P2(m, 2).solve_nonlinear(steps=10, tol=1e-12, maxit=100)); add("pile in soil with curved springs", rel([a[i+1] for i in range(n+1)], [o["disp"][i+1][0] for i in range(n+1)]), f"top moves {a[1]*1000:.3f} mm", known_issues(r)+known_issues(r["results"]))

def stages():
    # first storey built and loaded, then the second storey and a brace are added stress-free and more load comes
    m = model2({1:(0,0),2:(6,0),3:(0,4),4:(6,4),5:(0,8),6:(6,8)}, [(1,3,"B"),(2,4,"B"),(3,4,"A"),(3,5,"B"),(4,6,"B"),(5,6,"A"),(1,4,"brace",dict(type="truss"))], {1:"fixed",2:"fixed"}, [udl2(3, -30), nodal2(3, 25), udl2(6, -20), nodal2(5, 30)])
    r = eng.call("staged2d", dict(m, stages=[dict(name="one", elementsAdded=[1,2,3], loadIndices=[0,1], supportsAdded=[1,2]), dict(name="two", elementsAdded=[4,5,6,7], loadIndices=[2,3])]))
    one = json.loads(json.dumps(m)); one["elements"] = {k: v for k, v in m["elements"].items() if int(k) <= 3}; one["nodes"] = {k: v for k, v in m["nodes"].items() if int(k) <= 4}; one["loads"] = m["loads"][:2]; two = json.loads(json.dumps(m)); two["loads"] = m["loads"][2:]
    x, y = lin(one, 2), lin(two, 2); D = {k: np.array(y["disp"][k])+(np.array(x["disp"][k]) if k in x["disp"] else 0) for k in y["disp"]}
    a, b = engine_results(r["stages"][0]["results"], 2), engine_results(r["finalResults"], 2)
    add("construction stage 1, forces and movements", max(rel([a["disp"][k] for k in x["disp"]], list(x["disp"].values())), rel([a["forces"][k][q] for k in x["forces"] for q in x["forces"][k]], [v for f in x["forces"].values() for v in f.values()])))
    add("construction stage 2, movements", rel([b["disp"][k] for k in D], list(D.values())), "forces given" if b["forces"] else "the engine withholds forces and reactions once the structure has changed", known_issues(r)+known_issues(r["finalResults"]))

def vibration():
    m = building(1, 1, 2, braces=False); m["loads"] = [nodal(7, 10, 3, 0)] if "7" in m["nodes"] else []; 
    for s in m["sections"].values(): s["j"] = s["iy"]+s["iz"]
    node = max(m["nodes"].values(), key=lambda q: q["id"])["id"]; f0 = [1.0, 3.0, 4.5, 5.2, 7.0, 12.0, 20.0]; r = eng.call("harmonic3d", dict(solver=m, densities=RHO, frequencies=f0, dampingRatio=.04, responseNodeId=node, responseDof="x"))
    def f():
        o = OpsModel(m, 3, densities=RHO); o.handler(); ops.numberer("Plain"); ops.system("FullGeneral"); w = [math.sqrt(x) for x in ops.eigen("-fullGenLapack", 2)]; ops.wipeAnalysis(); o.handler(); ops.numberer("Plain"); ops.system("FullGeneral"); ops.algorithm("Linear"); M = []
        ops.integrator("GimmeMCK", 0.0, 0.0, 1.0); ops.analysis("Transient", "-noWarnings"); ops.analyze(1, 0.0); N = ops.systemSize(); K = np.array(ops.printA("-ret")).reshape(N, N)
        ops.integrator("GimmeMCK", 1.0, 0.0, 0.0); ops.analyze(1, 0.0); M = np.array(ops.printA("-ret")).reshape(N, N); return w, K, M, {n: ops.nodeDOFs(n) for n in o.xyz}
    w, K, M, dof = isolated(f); xi = .04; a0, a1 = 2*xi*w[0]*w[1]/(w[0]+w[1]), 2*xi/(w[0]+w[1]); F = np.zeros(len(K)); A, B = [], []
    for l in m["loads"]:
        for q, k in zip(("fx","fy","fz"), dof[l["data"]["nodeId"]]): F[k] += l["data"][q]
    for x, p in zip(f0, r["responsePoints"]): o = 2*math.pi*x; u = np.linalg.solve(K-o*o*M+1j*o*(a0*M+a1*K), F)[dof[node][0]]; A += [p["real"], abs(p["imag"])]; B += [u.real, abs(u.imag)]
    add("steady vibration under a harmonic force, 3D frame", rel(A, B), f"{len(f0)} frequencies, resonance {r['peakFrequency']} Hz", known_issues(r))

def constraints_direct():
    from gen import random_model
    worst = 0; k = 0; no = 0
    for seed in range(1, 200):
        m = random_model(seed, 3)
        if not m.get("constraints"): continue
        q = json.loads(json.dumps(m)); con = q.pop("constraints")
        try: r = eng.call("constrained3d", dict(solver=q, constraints=con)); o = lin(m, 3)
        except (EngineError, RuntimeError): no += 1; continue
        a = engine_results(r["results"] if "results" in r else r, 3); e = rel([a["disp"][n] for n in o["disp"]], list(o["disp"].values())); worst = max(worst, e); k += 1
    add("rigid links, diaphragms and ties through their own method", worst, f"{k} random structures, {no} refused as unstable")

def nonlinear_material():
    # propped cantilever, middle load: first yield, then collapse at 6 Mp / L
    L, Mp = 6.0, 80.0; m = model2({1:(0,0),2:(3,0),3:(6,0)}, [(1,2,"A"),(2,3,"A")], {1:"fixed",3:"rollerX"}, [nodal2(2, 0, -1.0)]); out = []
    for f in (.6, .85, .95, 1.0):
        q = json.loads(json.dumps(m)); q["loads"][0]["data"]["fz"] = -f*6*Mp/L; first = 16/3*Mp/L
        r = eng.call("nonlinearMaterial2d", dict(solver=q, materialModels={"1": dict(modelType="elastic_perfectly_plastic", fy=250.0, alpha=1e-4)}, sectionCapacities={k: dict(np=1e9, mp=Mp) for k in q["sections"]}, maxIter=200, tolerance=1e-8, nIncrements=50)); a = [d["uz"] for d in r["results"]["displacements"] if d["nodeId"] == 2][0]
        from run_plastic import collapse_ops
        EI = 2e8*S["A"]["iy"]; P = f*6*Mp/L; el = 7*P*L**3/768/EI; ex = el if P <= first else 7*first*L**3/768/EI+(P-first)*L**3/48/EI; out.append((f, round(a/-ex, 3), r["converged"], round(r["loadFactor"], 3)))
    add("approximate nonlinear material analysis, propped beam", "see note", f"load/collapse load, movement/exact, converged, load factor: {out}", known_issues(r)+known_issues(r["results"]))

if __name__ == "__main__":
    for f in (diagrams, cases_and_combinations, influence, moving, contact, cables, foundations, stages, vibration, constraints_direct, nonlinear_material):
        if len(sys.argv) > 1 and f.__name__ not in sys.argv[1:]: continue
        try: f()
        except EngineError as x: add(f.__name__, "engine refused", str(x)[:300])
        except Exception as x: add(f.__name__, "script error", traceback.format_exc()[-400:])
    if len(sys.argv) == 1: json.dump(OUT, open("results/other.json", "w"), indent=0)
