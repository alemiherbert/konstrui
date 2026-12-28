"""Is a structure the engine refuses really unstable? Load every node in every direction (so that no free motion can
hide), solve it in two OpenSees models that share no arithmetic, and call it stable when they agree and stay small."""
import random
from opsmodel import OpsModel
from compare import errors
from isolate import isolated

def probe(m, ndm):
    r = random.Random(1); q = {k: v for k, v in m.items() if k != "loads"}; f = lambda: r.uniform(-1, 1)
    q["loads"] = [dict(type="nodal", data=dict(nodeId=int(n["id"]), fx=f(), fz=f(), **({"my": 0.0} if ndm == 2 else dict(fy=f(), mx=0.0, my=0.0, mz=0.0)))) for n in m["nodes"].values()]
    return q

def stable(m, ndm, tol=1e-5):
    """(is it stable, largest displacement per kN, agreement)"""
    q = probe(m, ndm); L = max(max(c)-min(c) for c in zip(*[[n[k] for k in ("x","y","z") if k in n] for n in m["nodes"].values()]))
    try:
        a = isolated(lambda: OpsModel(q, ndm, release="hinge", loads="split").solve_linear()); b = isolated(lambda: OpsModel(q, ndm, release="native", loads="native", nsub=2).solve_linear())
    except RuntimeError: return False, None, None
    e = max(errors(a, b, ndm, L).values()); u = max(abs(x) for d in a["disp"].values() for x in d)
    return bool(e < tol and u < 50), u, e
