"""Linear statics on random structures. usage: run_random.py FIRST COUNT [2|3]"""
import json, sys, collections
from kengine import Engine, EngineError, known_issues
from opsmodel import OpsModel, engine_results
from compare import errors
from isolate import isolated
from gen import random_model
from stable import stable
from run_linear import size
from multiprocessing import Pool

def renumber(m, k=1000):
    """The same structure with every node id reversed: any change in the engine's answer is its own round-off."""
    m = json.loads(json.dumps(m)); f = lambda i: k-i
    m["nodes"] = {str(f(v["id"])): dict(v, id=f(v["id"])) for v in m["nodes"].values()}
    for t in ("elements", "connectors"):
        for v in (m.get(t) or {}).values(): v["nodeI"], v["nodeJ"] = f(v["nodeI"]), f(v["nodeJ"])
    m["supports"] = {str(i): dict(v, nodeId=f(v["nodeId"])) for i, v in enumerate(m["supports"].values(), 1)}
    for l in m["loads"]:
        if "nodeId" in l["data"]: l["data"]["nodeId"] = f(l["data"]["nodeId"])
    for c in m.get("constraints", []):
        for q in ("masterNode", "slaveNode"):
            if q in c: c[q] = f(c[q])
        if "slaveNodes" in c: c["slaveNodes"] = [f(i) for i in c["slaveNodes"]]
    return m

def scatter(m, ndm, mode, e, o, mp):
    """How far each program is from itself when only the arithmetic changes."""
    k = 1000; s = {}
    try:
        r = engine_results(ENG.call(f"linear{ndm}d", renumber(m, k)), ndm)
        r["disp"] = {k-n: v for n, v in r["disp"].items()}; r["reac"] = {k-n: v for n, v in r["reac"].items()}
        s["engine"] = max(errors(r, e, ndm, size(m), skip_reac=mp).values())
    except EngineError as x: s["engine"] = str(x)[:80]
    other = dict(release="hinge", loads="split", nsub=2) if mode["loads"] == "native" else dict(release="native", loads="native")
    def f(kw):
        q = OpsModel(m, ndm, **kw); res = q.solve_linear(); return res, q.condition() if len(ops_tags()) * q.ndf < 700 else None
    try:
        r, _ = isolated(f, other)
        for i in r["forces"]: r["forces"][i] = {q: v for q, v in r["forces"][i].items() if q in o["forces"][i]}
        s["opensees"] = max(errors(r, o, ndm, size(m), skip_reac=mp).values()); s["cond"] = isolated(f, mode)[1]
    except (RuntimeError, KeyError) as x: s["opensees"] = str(x)[:80]
    return s

def ops_tags():
    import openseespy.opensees as ops; return ops.getNodeTags()

def one(arg):
    seed, ndm = arg; global ENG
    if "ENG" not in globals(): ENG = Engine()
    m = random_model(seed, ndm); row = dict(seed=seed, dim=ndm, nodes=len(m["nodes"]), members=len(m["elements"]))
    try: r = ENG.call(f"linear{ndm}d", m); e = engine_results(r, ndm); row["warnings"] = known_issues(r)
    except EngineError as x: row["engine"] = str(x)[:300]; e = None
    mode = dict(release="native", loads="native") if seed % 2 else dict(release="hinge", loads="split")
    try: o = isolated(lambda: OpsModel(m, ndm, **mode).solve_linear())
    except RuntimeError as x: row["opensees"] = str(x)[:200]; o = None
    if o and not e: row["stable"], row["umax"], row["agree"] = stable(m, ndm)
    if e and o:
        mp = set()
        for c in m.get("constraints", []): mp |= {c["masterNode"], *c.get("slaveNodes", [c.get("slaveNode")])}
        row["err"] = errors(e, o, ndm, size(m), skip_reac=mp)
        if max(row["err"].values()) > 1e-7: row["scatter"] = scatter(m, ndm, mode, e, o, mp)
        row["umax"] = max(abs(x) for d in o["disp"].values() for x in d)
    return row

if __name__ == "__main__":
    a, n = int(sys.argv[1]), int(sys.argv[2]); dims = [int(sys.argv[3])] if len(sys.argv) > 3 else [2, 3]
    with Pool(4) as p: rows = p.map(one, [(s, d) for d in dims for s in range(a, a+n)], chunksize=8)
    json.dump(rows, open(f"results/random_linear.json", "w"))
    for d in dims:
        R = [r for r in rows if r["dim"] == d]; ok = [r for r in R if "err" in r]; w = sorted(ok, key=lambda r: -max(r["err"].values()))
        print(f"{d}D: {len(R)} models, compared {len(ok)}, engine refused {sum('engine' in r for r in R)}, OpenSees failed {sum('opensees' in r for r in R)}")
        for t in (1e-10, 1e-8, 1e-6, 1e-4, 1e-2): print(f"   worst error above {t:g}: {sum(max(r['err'].values()) > t for r in ok)}")
        for r in w[:12]: print("   ", r["seed"], r["nodes"], r["members"], {k: f"{v:.0e}" for k, v in r["err"].items()}, "self:", {k: (f"{v:.0e}" if isinstance(v, float) else v) for k, v in r.get("scatter", {}).items()}, r["warnings"])
        bad = [r for r in R if "engine" in r and r.get("stable")]
        print(f"   refused by the engine although OpenSees finds a stable structure: {len(bad)}")
        for r in bad[:15]: print("     ", r["seed"], r["nodes"], r["members"], f"umax {r['umax']:.2g} agree {r['agree']:.0e}", r["engine"][:230])
        why = collections.Counter(r["engine"].split(":")[1][:60] for r in R if "engine" in r); print("   refusals:", dict(why))
        print("   OpenSees alone failed:", [r["seed"] for r in R if "opensees" in r and "engine" not in r][:40])
