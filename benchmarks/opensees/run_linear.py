"""Linear statics: hand-picked cases, each with OpenSees modelled two ways (its own element loads and releases, and
nodes at the load points with separate hinges)."""
import json, sys, math
from kengine import Engine, EngineError, known_issues
from opsmodel import OpsModel, engine_results
from compare import errors
from isolate import isolated
import cases_linear as C

def size(m):
    xs = [list(n[k] for k in ("x","y","z") if k in n) for n in m["nodes"].values()]
    return max(max(c)-min(c) for c in zip(*xs))

def compare(eng, m, ndm, **kw):
    r = eng.call(f"linear{ndm}d", m); e = engine_results(r, ndm)
    o = isolated(lambda: OpsModel(m, ndm, **kw).solve_linear())
    return errors(e, o, ndm, size(m)), e, o, known_issues(r)

if __name__ == "__main__":
    eng = Engine(); out = []; info = eng.call("engine.info"); print({k: info[k] for k in ("engineVersion","engineCommit","hostVersion")})
    for ndm, cases in ((2, C.cases2()), (3, C.cases3())):
        for name, m in cases.items():
            row = dict(dim=ndm, case=name)
            for mode, kw in (("native", {}), ("split", dict(release="hinge", loads="split"))):
                try:
                    err, *_, ki = compare(eng, m, ndm, **kw); row[mode] = err; row["warnings"] = ki
                except (EngineError, Exception) as x: row[mode] = f"{type(x).__name__}: {x}"[:300]
            out.append(row)
            f = lambda d: d if isinstance(d, str) else f"{max(d.values()):.1e} ({max(d, key=d.get)})"
            print(f"{ndm}D {name:62s} native {f(row['native']):34s} split {f(row['split']):34s} {row.get('warnings') or ''}")
    bad = [r["case"] for r in out if isinstance(r["native"], str) or max(r["native"].values()) > 1e-6]
    print(f"\n{len(out)} chosen structures: {len(out)-len(bad)} agree within 1e-6 on everything; not: {bad}")
    json.dump(out, open("results/linear_cases.json", "w"), indent=1)
