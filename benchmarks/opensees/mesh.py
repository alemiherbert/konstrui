"""Splits every frame member of an engine model into n equal members, so that both programs can be refined."""
import copy, numpy as np

def subdivide(m, n, ndm):
    if n == 1: return copy.deepcopy(m)
    q = copy.deepcopy(m); q["elements"] = {}; q["loads"] = [l for l in q["loads"] if "elementId" not in l["data"]]
    xyz = {v["id"]: np.array([v[k] for k in ("x","y","z") if k in v], float) for v in m["nodes"].values()}
    nid = max(xyz); eid = 0; seg = {}
    q.setdefault("masses", {}) if m.get("masses") else None; lines = []
    for e in m["elements"].values():
        a, b = e["nodeI"], e["nodeJ"]; L = float(np.linalg.norm(xyz[b]-xyz[a])); k = 1 if e["type"] == "truss" else n
        nodes = [a]
        for i in range(1, k):
            nid += 1; p = xyz[a]+(xyz[b]-xyz[a])*i/k; nodes.append(nid)
            q["nodes"][str(nid)] = dict(id=nid, **dict(zip(("x","z") if ndm == 2 else ("x","y","z"), map(float, p))))
        nodes.append(b); ids = []
        for i in range(k):
            eid += 1; ids.append(eid); f = copy.deepcopy(e); f.update(id=eid, nodeI=nodes[i], nodeJ=nodes[i+1])
            for key in list(f):
                if (key.endswith("Start") and i > 0) or (key.endswith("End") and i < k-1): f.pop(key)
            q["elements"][str(eid)] = f
        seg[e["id"]] = ids; h = L/k
        for l in m["loads"]:
            d = l["data"]
            if d.get("elementId") != e["id"]: continue
            if l["type"] == "thermal": q["loads"] += [dict(type="thermal", data=dict(d, elementId=i)) for i in ids]
            elif l["type"] == "pointOnElement": i = min(int(d["a"]/h), k-1); q["loads"].append(dict(type=l["type"], data=dict(d, elementId=ids[i], a=d["a"]-i*h)))
            else:
                u, v = d.get("a") or 0.0, d.get("b") or L
                keys = [("qI","qJ")] if ndm == 2 else [("qXI","qXJ"),("qYI","qYJ"),("qZI","qZJ")]
                for i in range(k):
                    s, t = max(u, i*h), min(v, (i+1)*h)
                    if t-s < 1e-9*L: continue
                    g = dict(elementId=ids[i], a=max(s-i*h, 0.0), b=min(t-i*h, h*(1-1e-12)))
                    for x, y in keys: g[x], g[y] = (d.get(x, 0.0)+(d.get(y, 0.0)-d.get(x, 0.0))*(w-u)/(v-u) for w in (s, t))
                    q["loads"].append(dict(type=l["type"], data=g))
        for lm in m.get("masses", {}).get("line", []):
            if lm["elementId"] == e["id"]: lines += [dict(lm, elementId=i) for i in ids]
    if lines: q["masses"] = dict(q["masses"], line=lines)
    q["_seg"] = seg; return q

def strip(q): return {k: v for k, v in q.items() if not k.startswith("_")}

def member_ends(res, seg, two):
    """forces of the original members from the first and last piece"""
    out = {}
    for e, ids in seg.items():
        a, b = res["forces"][ids[0]], res["forces"][ids[-1]]; out[e] = {k: (a if k.endswith("Start") else b)[k] for k in a}
    return dict(disp=res["disp"], reac=res["reac"], forces=out)
