"""P-Delta and buckling on random frames. usage: run_random2.py FIRST COUNT [nodal|all].
nodal: loads at the joints only, so the axial force is constant in each member and both meshes refine evenly. Loads are scaled to a quarter of the
critical load the engine finds, so a wrong buckling factor also shows as a wrong P-Delta answer."""
import json, sys, collections
from multiprocessing import Pool
from run_second import *
from gen import random_model

LOADS = sys.argv[3] if len(sys.argv) > 3 else "nodal"

def one(arg):
    seed, ndm = arg; global ENG
    if "ENG" not in globals(): ENG = Engine()
    m = random_model(seed, ndm, trusses=True, constraints=False, thermal=False, shear=0, inclined=(ndm == 2))
    if ndm == 3: m = no_twist(m)
    for s in m["supports"].values():                       # settlements do not scale with the load
        for k in ("dx","dy","dz","drx","dry","drz"): s.pop(k, None)
    if LOADS == "nodal":
        rnd = __import__("random").Random(seed); free = [n["id"] for n in m["nodes"].values()]; z = -40.0
        m["loads"] = [dict(type="nodal", data=dict(nodeId=n, fx=rnd.uniform(-8, 8), fz=rnd.uniform(1.5, .2)*z, **({"my": 0.0} if ndm == 2 else dict(fy=rnd.uniform(-8, 8), mx=0.0, my=0.0, mz=0.0)))) for n in free]
    m["loads"] = [l for l in m["loads"] if m["elements"].get(str(l["data"].get("elementId")), {}).get("type") != "truss"]
    row = dict(seed=seed, dim=ndm, members=len(m["elements"]))
    if not m["loads"] or len(m["elements"]) > (10 if ndm == 2 else 7): return None
    try:
        q4 = subdivide(m, 4, ndm); b = ENG.call(f"buckling{ndm}d", strip(q4), numModes=3); lam = b["modes"][0]["loadFactor"]
    except EngineError as x: row["engine"] = str(x)[:200]; return row
    row["engine_factor"] = [x["loadFactor"] for x in b["modes"]]; row["warnings"] = known_issues(b)
    hi = 4
    try:
        a, c = ops_buckling(m, ndm, hi, 1e-3*lam), ops_buckling(m, ndm, 2*hi, 1e-3*lam); row["opensees_factor"] = [y+(y-x)/3 for x, y in zip(a, c)][:3]
        row["buckling"] = abs(lam/row["opensees_factor"][0]-1) if row["opensees_factor"] else None
        if row["buckling"] and row["buckling"] > .01:       # is it the mesh? refine both once more
            row["coarse"] = row["buckling"]; b8, b16 = (ENG.call(f"buckling{ndm}d", strip(subdivide(m, k, ndm)), numModes=1)["modes"][0]["loadFactor"] for k in (8, 16))
            c2 = ops_buckling(m, ndm, 4*hi, 1e-3*lam); fine = c2[0]+(c2[0]-c[0])/3; row["buckling"] = abs(b16+(b16-b8)/3/1.0-fine)/fine; row["fine"] = [b8, b16, fine]
        s = 0.25*lam; g = json.loads(json.dumps(m))
        for l in g["loads"]:
            for k in l["data"]:
                if k not in ("nodeId", "elementId", "a", "b"): l["data"][k] *= s
        ref = extrapolate(ops_pdelta(g, ndm, hi, steps=4), ops_pdelta(g, ndm, 2*hi, steps=4)); q = subdivide(g, 4, ndm)
        r = ENG.call(f"pdelta{ndm}d", strip(q), maxIter=300, tolerance=1e-10); e = member_ends(engine_results(r["results"], ndm), q["_seg"], ndm == 2)
        for i in ref["forces"]:
            if m["elements"][str(i)]["type"] == "truss": ref["forces"][i] = {k: v for k, v in ref["forces"][i].items() if k in ("nStart", "nEnd")}
        row["pdelta"] = errors(e, ref, ndm, size(m)); lin = engine_results(r["linearResults"], ndm)
        row["effect"] = errors(dict(lin, forces={i: e["forces"][i] for i in e["forces"]}), ref, ndm, size(m))["translation"]; row["state"] = [r["converged"], r["isStable"]]
    except (EngineError, RuntimeError, IndexError) as x: row["other"] = f"{type(x).__name__} {x}"[:200]
    return row

if __name__ == "__main__":
    a, n = int(sys.argv[1]), int(sys.argv[2])
    with Pool(4) as p: rows = [r for r in p.imap_unordered(one, [(s, d) for d in (2, 3) for s in range(a, a+n)], chunksize=4) if r]
    json.dump(rows, open(f"results/random_second_order_{LOADS}.json", "w"))
    for d in (2, 3):
        R = [r for r in rows if r["dim"] == d]; B = [r for r in R if r.get("buckling") is not None]; P = [r for r in R if "pdelta" in r]
        print(f"{d}D: {len(R)} models; buckling compared {len(B)}, P-Delta compared {len(P)}, refused {collections.Counter(r['engine'][:150] for r in R if 'engine' in r).most_common(5)}, other {collections.Counter(r['other'][:70] for r in R if 'other' in r).most_common(4)}")
        for nm, V in (("buckling", sorted(((r["buckling"], r) for r in B), key=lambda t: -t[0])), ("pdelta", sorted(((max(r["pdelta"].values()), r) for r in P), key=lambda t: -t[0]))):
            v = [x for x, _ in V]; print(f"   {nm}: median {np.median(v):.1e}, 95% under {np.quantile(v, .95):.1e}, worst {v[0]:.1e}; above 1%: {sum(x > .01 for x in v)}")
            for x, r in V[:7]: print("     ", f"{x:.1e}", r["seed"], r["members"], "engine", [f"{q:.5g}" for q in r["engine_factor"]], "OpenSees", [f"{q:.5g}" for q in r.get("opensees_factor", [])], {k: f"{q:.0e}" for k, q in r.get("pdelta", {}).items()} if nm == "pdelta" else "", r.get("state"), r["warnings"])
