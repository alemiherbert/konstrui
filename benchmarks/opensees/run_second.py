"""Second-order (P-Delta), linear buckling and large displacements against OpenSees.

P-Delta: OpenSees' PDelta transformation carries the axial force along the chord of each element only, so members are
split and the answers at n and 2n pieces extrapolated (error ~ 1/n^2) to include the curvature inside a member.
Buckling: K and the geometric stiffness are taken out of OpenSees (its own assembled matrices before and after the
axial forces are applied), and the load factor is the smallest eigenvalue of that pair, extrapolated the same way."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, math, sys
import numpy as np
from kengine import Engine, EngineError, known_issues
from opsmodel import OpsModel, engine_results
from compare import errors
from isolate import isolated
from mesh import subdivide, strip, member_ends
from cases_linear import *
import openseespy.opensees as ops

def size(m):
    xs = [list(n[k] for k in ("x","y","z") if k in n) for n in m["nodes"].values()]; return max(max(c)-min(c) for c in zip(*xs))

def ops_pdelta(m, ndm, n, transf="PDelta", steps=5):
    return isolated(lambda: OpsModel(m, ndm, transf=transf, nsub=n, release="hinge", loads="split", truss_as_beam=True).solve_nonlinear(steps=steps, tol=1e-10))

def extrapolate(a, b, p=2):
    """a at n, b at 2n pieces, error ~ n^-p"""
    c = 2**p-1
    f = lambda x, y: ({k: f(x[k], y[k]) for k in y} if isinstance(y, dict) else [f(u, v) for u, v in zip(x, y)] if isinstance(y, list) else y+(y-x)/c)
    return f(a, b)

def ops_buckling(m, ndm, n, s=1e-6):
    """load factors from OpenSees' own matrices; s: the small load factor at which its geometric stiffness is read"""
    def f():
        o = OpsModel(m, ndm, transf="PDelta", nsub=n, release="hinge", loads="split", truss_as_beam=True)
        o.apply_loads(s); o.handler(); ops.numberer("Plain"); ops.system("FullGeneral"); ops.algorithm("Newton"); ops.test("NormDispIncr", 1e-14, 30, 0)
        def K():
            ops.integrator("LoadControl", 0.0); ops.analysis("Static", "-noWarnings"); ops.analyze(1); N = ops.systemSize(); return np.array(ops.printA("-ret")).reshape(N, N)
        K0 = K(); ops.integrator("LoadControl", 1.0); ops.analysis("Static", "-noWarnings"); ops.analyze(1); K1 = K()
        w = np.linalg.eigvals(np.linalg.solve(K0, -(K1-K0)/s)); w = w[(np.abs(w.imag) < 1e-6*np.abs(w).max())].real; w = w[w > 1e-4*w.max()]
        return sorted((1/w).tolist())[:8]
    return isolated(f)

# -- structures -------------------------------------------------------------------------------------------------------
def frames2():
    c = {}; EI = 2e8*8e-5
    P = lambda k, L: -k*math.pi**2*EI/L**2
    c["cantilever column, sideways load, P = 0.5 Pcr"] = model2({1:(0,0),2:(0,4)}, [(1,2,"A")], {1:"fixed"}, [nodal2(2, 5, P(.125, 4))])
    c["pin-ended column with a side load, P = 0.5 Pcr"] = model2({1:(0,0),2:(0,4)}, [(1,2,"A")], {1:"pinned",2:"rollerZ"}, [nodal2(2, 0, P(.5, 4)), udl2(1, 6)])
    c["sway portal, fixed feet"] = model2({1:(0,0),2:(0,5),3:(8,5),4:(8,0)}, [(1,2,"A"),(2,3,"B"),(3,4,"A")], {1:"fixed",4:"fixed"}, [nodal2(2, 15, -500), nodal2(3, 0, -500), udl2(2, -15)])
    c["portal with a leaning column"] = model2({1:(0,0),2:(0,5),3:(8,5),4:(8,0),5:(14,5),6:(14,0)}, [(1,2,"B"),(2,3,"B"),(3,4,"B"),(3,5,"B",dict(hingeStart=True,hingeEnd=True)),(5,6,"A",dict(hingeStart=True,hingeEnd=True))], {1:"fixed",4:"fixed",6:"pinned"}, [nodal2(2, 20, -300), nodal2(3, 0, -300), nodal2(5, 0, -900)])
    c["braced portal, pinned beams"] = model2({1:(0,0),2:(0,4),3:(6,4),4:(6,0)}, [(1,2,"A"),(2,3,"B",dict(hingeStart=True,hingeEnd=True)),(3,4,"A"),(1,3,"brace",dict(type="truss"))], {1:"pinned",4:"pinned"}, [nodal2(2, 30, -700), nodal2(3, 0, -700), udl2(1, 5)])
    c["tension stiffening"] = model2({1:(0,0),2:(4,0)}, [(1,2,"A")], {1:"fixed"}, [nodal2(2, 800, -10)])
    c["gable frame"] = model2({1:(0,0),2:(0,5),3:(9,7),4:(18,5),5:(18,0)}, [(1,2,"B"),(2,3,"A"),(3,4,"A"),(4,5,"B")], {1:"fixed",5:"pinned"}, [udl2(2, -22), udl2(3, -22), nodal2(2, 20), nodal2(3, 0, -40)])
    return c

STIFF_TWIST = {k: dict(v, j=20*(v["iy"]+v["iz"])) for k, v in S.items()}
def no_twist(m):
    """The engine's geometric stiffness has the torsional (Wagner) term and OpenSees' has not; a large J takes twist out
    of the buckling comparison. The term itself is checked against its formula in run_torsion."""
    m = json.loads(json.dumps(m))
    for s in m["sections"].values(): s["j"] = 20*(s["iy"]+s["iz"])
    return m

def frames3():
    c = {}
    c["column bent about both axes"] = model3({1:(0,0,0),2:(0,0,4)}, [(1,2,"B")], {1:"111111"}, [nodal(2, 5, 3, -1500)])
    c["skew column, axial force and moments"] = model3({1:(0,0,0),2:(1,1.5,4)}, [(1,2,"B")], {1:"111111"}, [nodal(2, -150+3, -225, -600, 1, 2, 3)])
    m = building(1, 1, 2, braces=False, q=-60.0, col="B", beam="B"); 
    for e in m["elements"].values(): e["materialId"] = 1
    m["loads"] += [nodal(k, 0, 0, -700) for k in (5, 6, 7, 8, 9, 10, 11, 12)]; c["two-storey space frame, sway"] = m
    m = building(2, 1, 3, q=-40.0, col="B", beam="B", pin_beams=True)
    for e in m["elements"].values(): e["materialId"] = 1
    m["loads"] += [nodal(k, 0, 0, -400) for k in range(7, 25)]; c["three storeys, braced one way, pinned cross beams"] = m
    m = building(2, 1, 3, q=-40.0, col="B", beam="B", braces=False)
    for e in m["elements"].values(): e["materialId"] = 1
    for i in (1, 3, 5): m["elements"][str(i)]["rollAngle"] = 90.0
    m["loads"] += [nodal(k, 0, 0, -400) for k in range(7, 25)]; c["three storeys, unbraced, some columns turned 90"] = m
    return c

if __name__ == "__main__":
    eng = Engine(); out = []
    for ndm, cases in ((2, frames2()), (3, frames3())):
        for name, m in cases.items():
            L = size(m); row = dict(dim=ndm, case=name); hi = 8 if len(m["elements"]) > 8 else 16
            try:
                ref = extrapolate(ops_pdelta(m, ndm, hi), ops_pdelta(m, ndm, 2*hi))
                lam = None
                mb = no_twist(m) if ndm == 3 else m
                a, b = ops_buckling(mb, ndm, hi//2), ops_buckling(mb, ndm, hi); row["buckling OpenSees"] = lam = [y+(y-x)/3 for x, y in zip(a, b)][:4]
                for n in (1, 4):
                    q = subdivide(m, n, ndm); r = eng.call(f"pdelta{ndm}d", strip(q), maxIter=200, tolerance=1e-9)
                    e = engine_results(r["results"], ndm); e = member_ends(e, q["_seg"], ndm == 2) if n > 1 else e
                    row[f"pdelta n={n}"] = errors(e, ref, ndm, L); row["converged"] = [r["converged"], r["isStable"], r["b2Factor"]]
                    lin = engine_results(r["linearResults"], ndm) if n == 1 else None
                    if lin: row["second-order effect"] = errors(lin, ref, ndm, L)["translation"]
                    br = eng.call(f"buckling{ndm}d", strip(subdivide(mb, n, ndm)), numModes=4); row[f"buckling n={n}"] = [x["loadFactor"] for x in br["modes"]]; row["warnings"] = sorted(set(known_issues(r)) | set(known_issues(br)))
            except (EngineError, RuntimeError) as x: row["error"] = str(x)[:300]
            out.append(row); g = lambda k: f"{max(v for q, v in row[k].items()):.1e}" if k in row else "-"
            print(f"{ndm}D {name:52s} effect {row.get('second-order effect', 0):6.1%} | P-Delta 1 piece {g('pdelta n=1')} 4 pieces {g('pdelta n=4')} | buckling", " ".join(f"{x:.5g}" for x in row.get("buckling OpenSees", [])[:3]), "/ 1:", " ".join(f"{x:.5g}" for x in row.get("buckling n=1", [])[:3]), "/ 4:", " ".join(f"{x:.5g}" for x in row.get("buckling n=4", [])[:3]), row.get("converged"), row.get("warnings", ""), row.get("error", ""))
    json.dump(out, open("results/second_order.json", "w"), indent=1)
