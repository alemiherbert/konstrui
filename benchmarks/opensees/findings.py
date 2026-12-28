"""The smallest models for every fault and trap found, each run in both programs. Numbers 1, 2, 3, 4 and 8 were faults
in the engine, mended on 28 December 2026; results/before/findings.txt holds what the engine said before that."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, math
import numpy as np
from kengine import Engine, EngineError
from opsmodel import OpsModel, engine_results
from compare import errors
from isolate import isolated
from run_second import size, ops_buckling, subdivide, strip
from cases_linear import *
import openseespy.opensees as ops
eng = Engine(); P = dict(releaseMyStart=True, releaseMzStart=True, releaseMyEnd=True, releaseMzEnd=True); RHO = {"1": 7850.0, "2": 2500.0}
def lin(m): return isolated(lambda: OpsModel(m, 3, release="hinge", loads="split").solve_linear())
def ask(method, inp, **o):
    try: return eng.call(method, inp, **o), None
    except EngineError as x: return None, str(x)
def show(n, text): print(f"\n{n}\n    "+"\n    ".join(text))

def roll():
    """1. (mended) A frame member turned by exactly 90, 180 or 270 degrees, with an end release, over a support that is free the same way"""
    T = []
    for a in (0.0, 45.0, 90.0, 180.0, 89.999999):
        m = model3({1:(0,0,0),2:(0,0,4),3:(5,0,4),4:(5,0,0)}, [(1,2,"A",dict(releaseMzStart=True, rollAngle=a)),(2,3,"B"),(3,4,"A")], {1: "111100" if a != 180 else "111010", 4: "111111"}, [nodal(2, 10, 5, -50)]); r, e = ask("linear3d", m); o = lin(m)
        T.append(f"roll {a!s:<10} "+(f"refused: {e[17:120]}" if e else f"solved, error against OpenSees {max(errors(engine_results(r, 3), o, 3, size(m)).values()):.0e}")+f"   (OpenSees: top moves {o['disp'][2][0]*1000:.3f} mm)")
    m = json.load(open("models/wrong_answer_13_members.json")); r, e = ask("linear3d", m); o = lin(m)
    T.append("13-member frame, one member at 180: "+("refused" if e else f"movements up to {100*max(abs(x-y) for d in r['displacements'] for x, y in zip((d['ux'], d['uy'], d['uz']), o['disp'][d['nodeId']]))/max(abs(v) for u in o['disp'].values() for v in u[:3]):.0f} % off the largest one, given with the warnings {sorted(set(d.get('phase') or d.get('code') for d in r.get('structuredDiagnostics', [])))}")); return T
def connector():
    """2. (mended) A connector with length, in a frame that also has a sloping member with both bending releases at one end"""
    T = []
    for lab, con, tip, rel in (("as found", True, (4,3,3.5), P), ("without the connector", False, (4,3,3.5), P), ("arm level", True, (4,3,3), P), ("only one release", True, (4,3,3.5), dict(releaseMyEnd=True))):
        N = {1:(0,0,0),2:(0,0,3),3:(4,0,3),4:tip}; S0 = {1:"111111"}; x = {}; q = {k: v for k, v in rel.items() if k.endswith("End")}
        if con: N[5] = (1, 0, 3); S0[5] = "111111"; x["connectors"] = {"1": dict(id=1, nodeI=2, nodeJ=5, kAxial=1e4, kShear=1e4, kShearZ=1e4, kMoment=1e4, kBendY=1e4, kBendZ=1e4)}
        S0[4] = "111000"; m = model3(N, [(1,2,"C"),(2,3,"B"),(3,4,"A",q)], S0, [nodal(3, 1, 2, -3)], **x); r, e = ask("linear3d", m); o = lin(m)
        T.append(f"{lab:24s} "+(f"refused: {e[17:150]}" if e else f"solved, error against OpenSees {max(errors(engine_results(r, 3), o, 3, size(m)).values()):.0e}"))
    return T
def pinned_brace(foot="111000", brace=None):
    return model3({1:(0,0,0),2:(0,0,4),3:(3,2,0)}, [(1,2,"C"),(3,2,"A",dict(brace or P))], {1:"111111",3:foot}, [nodal(2, 10, 5, -200)])
def pinned():
    """3. (mended) A brace with pinned ends standing on a pinned support, in 3D"""
    T = []; b = isolated_buckling(pinned_brace("111111"))
    for lab, m in (("frame member released at both ends, support 111000", pinned_brace()), ("truss bar, support 111000", pinned_brace(brace=dict(type="truss"))), ("frame member, support also holds rotation 111111", pinned_brace("111111"))):
        t = []
        for name, meth, inp, o in (("linear", "linear3d", m, {}), ("P-Delta", "pdelta3d", m, dict(maxIter=50, tolerance=1e-6)), ("buckling", "buckling3d", m, dict(numModes=1)), ("frequencies", "modal3d", dict(solver=m, densities=RHO), dict(numModes=2)), ("time history", "timeHistory3d", dict(solver=m, densities=RHO, timeStep=.01, nSteps=5, method="newmark", groundAccelX=[0,1,1,1,1,1]), {}), ("large displacement", "corotational3d", m, dict(maxIter=50, tolerance=1e-8, nIncrements=5))):
            r, e = ask(meth, inp, **o); t.append(f"{name} {'REFUSED' if e else 'NOT CONVERGED' if not r.get('converged', True) else 'ok' if meth != 'buckling3d' else round(r['modes'][0]['loadFactor'], 2)}")
        T.append(f"{lab}: "+", ".join(t))
    return T+[f"OpenSees' buckling factor for the same frame, members in 4 pieces: {b:.2f}"]
def isolated_buckling(m): return ops_buckling(m, 3, 4, s=1e-3)[0]
def curved_shells():
    """4. (mended) Shells on a curved strip that twists: do finer meshes close in on the solid model?"""
    from shells import panel, ShellModel
    b, t, E, p = 1.0, .1, 30000.0, -.01; T = ["quarter of a ring, strip 1.0 x 0.1 m, pushed sideways at its tip; solid: 20-node bricks in OpenSees, see bricks.py"]
    for R, solid, kind, N in [(R, w, *q) for R, w in ((10.0, -.746), (3.0, -.0179), (1.0, -.000482)) for q in (("quad9s", (8, 16, 32)), ("quads", (16, 32, 64)), ("curvedShells", (16, 32, 64)), ("plates", (16, 32, 64)))]:
        v = []
        for n in N:
            m, at = panel(kind, n, n//4, lambda a, y: (R*math.sin(math.pi/2*a), b*y, R*math.cos(math.pi/2*a)), lambda a, y, q: "111111" if a == 0 else None, E, 0.0, t); q = 2 if kind == "quad9s" else 1; NY = n//4*q; W = [0]*(NY+1)
            for e in range(n//4):
                for k, x in enumerate([1/6, 4/6, 1/6] if q == 2 else [.5, .5]): W[e*q+k] += x/(n//4)
            m["loads"] = [nodal(at(1, j/NY), 0, p*W[j], 0) for j in range(NY+1)]; r, e = ask("linear3d", m); s = [d["uy"] for d in r["displacements"] if d["nodeId"] == at(1, 0)][0]
            ShellModel.partner = None; o = isolated(lambda: ShellModel(m, 3).solve_linear())["disp"][at(1, 0)][1] if n == N[-1] else None; v.append(f"{s*1000:.4g}")
        T.append(f"radius {R:4.0f} m, {kind:13s} "+", ".join(f"{n}: {x}" for n, x in zip(N, v))+f" mm; OpenSees' own shells {o*1000:.4g}, solid {solid:.4g}, engine off by {100*(float(v[-1])/solid-1):+.1f} %")
    return T
def one_piece():
    """5. Buckling and second-order answers with each member left whole (a modelling limit, not a fault)"""
    L = 4.0; Pe = math.pi**2*2e8*8e-5/L**2; T = []; ref = None
    for n in (1, 2, 4, 8):
        m = subdivide(model2({1:(0,0),2:(0,4)}, [(1,2,"A")], {1:"pinned",2:"rollerZ"}, [nodal2(2, 0, -Pe/2)]), n, 2); q = subdivide(model2({1:(0,0),2:(0,5),3:(8,5),4:(8,0),5:(14,5),6:(14,0)}, [(1,2,"B"),(2,3,"B"),(3,4,"B"),(3,5,"B",dict(hingeStart=True,hingeEnd=True)),(5,6,"A",dict(hingeStart=True,hingeEnd=True))], {1:"fixed",4:"fixed",6:"pinned"}, [nodal2(2, 20, -300), nodal2(3, 0, -300), nodal2(5, 0, -900)]), n, 2)
        if ref is None: u, v = (ops_buckling(q, 2, k, s=1e-3)[0] for k in (16, 32)); ref = v+(v-u)/3
        a, b = (eng.call("buckling2d", strip(x), numModes=1)["modes"][0]["loadFactor"] for x in (m, q)); T.append(f"{n} piece(s) per member: pin-ended column at half its Euler load {a:.3f} (exact 2.000), portal with a leaning column {b:.2f} (OpenSees with 16 and 32 pieces, extrapolated: {ref:.2f})")
    return T
def opensees_release():
    """6. OpenSees 3.8.0: a released 3D beam end is ignored under a point load on the beam"""
    def f(kind):
        ops.wipe(); ops.model("basic", "-ndm", 3, "-ndf", 6); ops.node(1, 0., 0., 0.); ops.node(2, 6., 0., 0.); ops.fix(1, *[1]*6); ops.fix(2, *[1]*6); ops.node(3, 8., 0., 0.); ops.geomTransf("Linear", 1, 0., 0., 1.); ops.element("elasticBeamColumn", 2, 2, 3, .01, 2e8, 7.7e7, 1e-6, 8e-5, 8e-5, 1); ops.element("elasticBeamColumn", 1, 1, 2, .01, 2e8, 7.7e7, 1e-6, 8e-5, 8e-5, 1, "-releasez", 3, "-releasey", 3)
        ops.timeSeries("Linear", 1); ops.pattern("Plain", 1, 1); ops.eleLoad("-ele", 1, "-type", *(("-beamPoint", -10.0, 0.0, .5) if kind == "point" else ("-beamUniform", -10.0, 0.0))); ops.system("FullGeneral"); ops.numberer("Plain"); ops.constraints("Transformation"); ops.integrator("LoadControl", 1.0); ops.algorithm("Linear"); ops.analysis("Static"); ops.analyze(1); return ops.eleResponse(1, "localForce")
    a, b = isolated(lambda: f("point")), isolated(lambda: f("uniform")); return [f"moments at the released ends: point load {a[5]:.2f} and {a[11]:.2f} (should be 0), even load {b[5]:.2f} and {b[11]:.2f}"]
def opensees_quake():
    """7. OpenSees 3.8.0: a 2D beam's own mass is counted twice in ground shaking"""
    # a stiff cantilever pushed by a slowly applied, then steady, ground acceleration a: tip moves -m a L^4 / 8EI
    L, E, A, I, m, a = 3.0, 2e8, .01, 8e-5, .5, 1.0; exact = m*a*L**4/8/E/I
    def f(nd):
        two = nd == 2; ops.wipe(); ops.model("basic", "-ndm", nd, "-ndf", 3 if two else 6); n = 8
        for i in range(n+1): ops.node(i+1, 0., *([L*i/n] if two else [0., L*i/n]))
        ops.fix(1, *[1]*(3 if two else 6)); ops.geomTransf("Linear", 1, *([] if two else [1., 0., 0.]))
        for i in range(n): ops.element("elasticBeamColumn", i+1, i+1, i+2, *((A, E, I, 1, "-mass", m, "-cMass") if two else (A, E, E/2.6, 1e-5, I, I, 1, "-mass", m, "-cMass")))
        ops.timeSeries("Path", 1, "-time", 0., 5., 100., "-values", 0., a, a); ops.pattern("UniformExcitation", 1, 1, "-accel", 1); ops.constraints("Plain"); ops.numberer("Plain"); ops.system("FullGeneral"); ops.algorithm("Linear"); ops.integrator("Newmark", .5, .25); ops.analysis("Transient", "-noWarnings"); ops.analyze(1200, .005); return -ops.nodeDisp(n+1, 1)
    return [f"tip movement by hand {exact*1000:.4f} mm; OpenSees 2D {isolated(lambda: f(2))*1000:.4f}, OpenSees 3D {isolated(lambda: f(3))*1000:.4f}"]

def loaded_bar():
    """8. (mended) A truss bar with a load across it: are its shear and bending there?"""
    T = []; bar = dict(type="truss")
    for nd, o, sup, tag in ((2, bar, ("pinned","pinned"), "truss bar"), (2, dict(hingeStart=True, hingeEnd=True), ("pinned","pinned"), "hinged member"), (3, bar, ("111000",)*2, "truss bar"), (3, P, ("111111",)*2, "released member")):
        m = (model2({1:(0,0),2:(4,0)}, [(1,2,"brace",o)], {1:sup[0],2:sup[1]}, [udl2(1, -10)]) if nd == 2 else model3({1:(0,0,0),2:(4,0,0)}, [(1,2,"brace",o)], {1:sup[0],2:sup[1]}, [udl(1, 0, -10)]))
        r, _ = ask(f"linear{nd}d", m); g = eng.call(f"diagrams{nd}d", dict(input=m, results=r) if nd == 2 else r); f = r["elementForces"][0]; big = max(abs(q["value"]) for d in g["moment" if nd == 2 else "momentY"] for q in d["points"])
        T.append(f"{nd}D {tag:16s} end shear {abs(f['vStart' if nd == 2 else 'vzStart']):5.2f} kN, largest bending {big:5.2f} kNm, reaction {abs(r['reactions'][0]['rz' if nd == 2 else 'fz']):5.2f} kN   (by hand: 20 kN, 20 kNm, 20 kN)")
    m = cases3()["truss bars with loads along them"]; r, _ = ask("linear3d", m); a, b = engine_results(r, 3)["forces"], lin(m)["forces"]
    for i, hand in ((1, (1.9, 3.8)), (2, (1.4737, 2.2105))): T.append(f"chosen case, bar {i}, shear at its start (local y, z): engine {abs(a[i]['vyStart']):.4f}, {abs(a[i]['vzStart']):.4f}; OpenSees {abs(b[i]['vyStart']):.4f}, {abs(b[i]['vzStart']):.4f}; by hand {hand[0]:.4f}, {hand[1]:.4f}")
    return T

if __name__ == "__main__":
    for f in (roll, connector, pinned, curved_shells, one_piece, opensees_release, opensees_quake, loaded_bar): show(f.__doc__, f())
