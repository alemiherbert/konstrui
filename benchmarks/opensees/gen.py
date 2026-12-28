"""Random structures for the linear comparison. Everything the engine's linear frame solver accepts is drawn:
skew and reversed members, roll angles, stated local axes, end releases, shear areas, trusses, springs, settlements,
inclined supports, connectors, constraints, and every member load, in distorted grids and in random space graphs."""
import math, random
from cases_linear import model2, model3

def logu(r, a, b): return math.exp(r.uniform(math.log(a), math.log(b)))
def sections(r, two, n=4, shear=0.25):
    out = {}
    for i in range(n):
        h, b = logu(r, .08, .9), logu(r, .05, .5); A = b*h*logu(r, .15, 1); I1 = A*h*h/12*r.uniform(1, 2.2); I2 = A*b*b/12*r.uniform(.4, 1.6)
        if two:
            s = dict(a=A, iz=I1)
            if r.random() < shear: s["asY"] = A*r.uniform(.3, .85)
        else:
            s = dict(a=A, iy=I1, iz=I2, j=min(I1, I2)*logu(r, .01, 2))
            if r.random() < shear: s["asY"] = A*r.uniform(.3, .85)
            if r.random() < shear: s["asZ"] = A*r.uniform(.3, .85)
        out[f"s{i}"] = s
    return out

def geometry(r, two):
    """nodes {id: xyz}, edges [(i, j)], base nodes"""
    kind = r.choice(["grid", "grid", "graph"])
    if kind == "grid":
        nx, ny, nz = r.randint(1, 3), (0 if two else r.randint(1, 2)), r.randint(1, 3); jit = r.choice([0, 0, .15, .8])
        B = [r.uniform(2, 9) for _ in range(3)]; ids = {}; nodes = {}
        for k in range(nz+1):
            for j in range(ny+1):
                for i in range(nx+1):
                    n = len(ids)+1; ids[i, j, k] = n
                    nodes[n] = tuple(c*b + (r.uniform(-jit, jit) if c or jit > .5 else 0) for c, b in zip((i, j, k), B))
        E = []
        for (i, j, k), n in ids.items():
            if k < nz: E.append((n, ids[i, j, k+1]))
            if k and i < nx: E.append((n, ids[i+1, j, k]))
            if k and j < ny: E.append((n, ids[i, j+1, k]))
            if k < nz and i < nx and r.random() < .2: E.append((n, ids[i+1, j, k+1]))
            if k < nz and j < ny and r.random() < .2: E.append((n, ids[i, j+1, k+1]))
        base = [n for (i, j, k), n in ids.items() if k == 0]
    else:
        n = r.randint(2, 9); nodes = {}
        while len(nodes) < n:
            p = tuple(r.uniform(-6, 6) for _ in range(3))
            if all(math.dist(p, q) > .5 for q in nodes.values()): nodes[len(nodes)+1] = p
        E = [(r.randint(1, i-1), i) for i in range(2, n+1)]
        for _ in range(r.randint(0, n)):
            a, b = r.sample(range(1, n+1), 2)
            if (a, b) not in E and (b, a) not in E: E.append((a, b))
        base = r.sample(range(1, n+1), r.randint(1, min(3, n)))
    if two: nodes = {i: (p[0], p[2]) for i, p in nodes.items()}
    E = [(b, a) if r.random() < .5 else (a, b) for a, b in E]
    r.shuffle(E); return nodes, E, base

def load3(r, e, L):
    k = r.random(); q = lambda s=20: r.uniform(-s, s)
    if k < .35:
        d = dict(elementId=e, qYI=q(), qYJ=q(), qZI=q(), qZJ=q())
        if r.random() < .4: d["qXI"], d["qXJ"] = q(), q()
        if r.random() < .5: a, b = sorted((r.uniform(0, L), r.uniform(0, L))); d["a"], d["b"] = a, max(b, min(L, a+.02*L))
        return dict(type="distributed", data=d)
    if k < .7: return dict(type="pointOnElement", data=dict(elementId=e, a=r.uniform(0.02, .98)*L, px=q(30), py=q(30), pz=q(30)))
    d = dict(elementId=e, dtUniform=q(40), dtGradientY=q(30), dtGradientZ=q(30))
    if r.random() < .7: d.update(alpha=r.uniform(8e-6, 2.4e-5), depthY=r.uniform(.05, .8), depthZ=r.uniform(.05, .8))
    return dict(type="thermal", data=d)
def load2(r, e, L):
    k = r.random(); q = lambda s=20: r.uniform(-s, s)
    if k < .5:
        d = dict(elementId=e, qI=q(), qJ=q())
        if r.random() < .5: a, b = sorted((r.uniform(0, L), r.uniform(0, L))); d["a"], d["b"] = a, max(b, min(L, a+.02*L))
        return dict(type=r.choice(["distributed", "distributed", "axialDistributed"]), data=d)
    if k < .8:
        d = dict(elementId=e, a=r.uniform(.02, .98)*L, p=q(30))
        if r.random() < .5: d["px"] = q(30)
        if r.random() < .5: d["my"] = q(30)
        return dict(type="pointOnElement", data=d)
    d = dict(elementId=e, dtUniform=q(40), dtGradient=q(30))
    if r.random() < .7: d.update(alpha=r.uniform(8e-6, 2.4e-5), depth=r.uniform(.05, .8))
    return dict(type="thermal", data=d)

def random_model(seed, ndm, trusses=True, constraints=True, thermal=True, shear=.25, loads=True, inclined=True):
    r = random.Random(seed*2+ndm-2); two = ndm == 2
    nodes, E, base = geometry(r, two); secs = sections(r, two, shear=shear); S = list(secs); mem = []
    prel = r.choice([0, .1, .3])
    for a, b in E:
        o = dict(mat=r.choice([1, 2])); s = r.choice(S)
        if trusses and r.random() < .1: o["type"] = "truss"
        elif two:
            for k in ("hingeStart", "hingeEnd"):
                if r.random() < prel: o[k] = True
        else:
            for k in ("releaseMyStart", "releaseMzStart", "releaseTStart", "releaseMyEnd", "releaseMzEnd", "releaseTEnd"):
                if r.random() < prel*(.4 if "T" in k else 1): o[k] = True
            if r.random() < .3: o["rollAngle"] = r.choice([90.0, 180.0, r.uniform(-180, 180)])
            elif r.random() < .15:
                v = [r.uniform(-1, 1) for _ in range(3)]; d = [p-q for p, q in zip(nodes[b], nodes[a])]; L = math.dist(nodes[a], nodes[b])
                cr = math.sqrt(sum(c*c for c in (v[1]*d[2]-v[2]*d[1], v[2]*d[0]-v[0]*d[2], v[0]*d[1]-v[1]*d[0])))/L
                if cr > .2: o.update(localYx=v[0], localYy=v[1], localYz=v[2])
        mem.append((a, b, s, o))
    sup = {}
    for k, n in enumerate(base):
        full = "fixed" if two else "111111"; t = r.random()
        if k == 0 or t < .35: kind = full
        elif two: kind = r.choice(["pinned", "pinned", "rollerX", "rollerZ", "guidedX", "guidedZ", "spring", "inclinedRoller" if inclined else "pinned"])
        else: kind = r.choice(["111000", "111000", "001000", "011000", "111011", "spring", "inclined" if inclined else "111000"])
        o = {}
        if two:
            if kind == "spring": o = dict(kx=logu(r, 1e2, 1e6), ky=logu(r, 1e2, 1e6), kz=logu(r, 1e2, 1e5)); o["angle"] = r.uniform(-3, 3)
            elif kind == "inclinedRoller": o = dict(angle=r.uniform(-3, 3))
            elif r.random() < .3:
                if kind in ("fixed","pinned","rollerX","guidedX"): o["dz"] = r.uniform(-.02, .02)
                if kind in ("fixed","pinned","rollerZ","guidedZ"): o["dx"] = r.uniform(-.02, .02)
                if kind in ("fixed","guidedX","guidedZ"): o["dry"] = r.uniform(-.004, .004)
        else:
            if kind == "spring":
                kind = "000000"; o = dict(kx=logu(r, 1e2, 1e6), ky=logu(r, 1e2, 1e6), kz=logu(r, 1e2, 1e6), krx=logu(r, 1e2, 1e5), kry=logu(r, 1e2, 1e5), krz=logu(r, 1e2, 1e5))
            elif kind == "inclined": kind = "000000"; o = dict(isInclined=True, normalX=r.uniform(-1, 1), normalY=r.uniform(-1, 1), normalZ=r.uniform(.2, 1))
            elif r.random() < .3:
                for q, dk in enumerate(("dx","dy","dz","drx","dry","drz")):
                    if kind[q] == "1" and r.random() < .5: o[dk] = r.uniform(-.02, .02) if q < 3 else r.uniform(-.004, .004)
        sup[n] = (kind, o) if o else kind
    L = {i: math.dist(nodes[a], nodes[b]) for i, (a, b, *_) in enumerate(mem, 1)}; ld = []
    if loads:
        for n in nodes:
            if r.random() < .4:
                f = [r.uniform(-40, 40) for _ in range(3 if two else 6)]
                frames = [q for q in mem if n in q[:2] and q[3].get("type") != "truss" and not any("elease" in k or "inge" in k for k in q[3])]
                if not frames: f = f[:2]+[0.0] if two else f[:3]+[0.0]*3
                ld.append(dict(type="nodal", data=dict(nodeId=n, **dict(zip(("fx","fz","my") if two else ("fx","fy","fz","mx","my","mz"), f)))))
        for i, q in enumerate(mem, 1):
            sh = any(k in secs[q[2]] for k in ("asY", "asZ")) and q[3].get("type") != "truss"
            for _ in range(r.choice([0, 0, 1, 1, 2, 3])):
                l = (load2 if two else load3)(r, i, L[i])
                if l["type"] == "thermal" and (sh or not thermal): continue      # shear beams have no thermal load in OpenSees
                ld.append(l)
        if not ld: ld.append(dict(type="nodal", data=dict(nodeId=max(nodes), **({"fx": 5., "fz": -9., "my": 0.} if two else {"fx": 5., "fy": 3., "fz": -9., "mx": 0., "my": 0., "mz": 0.}))))
    x = {}
    if constraints and r.random() < .25:
        free = [n for n in nodes if n not in sup]
        if len(free) >= 2:
            a, b = r.sample(free, 2); t = r.choice(["equalDOF", "rigidLink"] + ([] if two else ["diaphragm"]))
            if t == "equalDOF": x["constraints"] = [dict(type=t, masterNode=a, slaveNode=b, dofs=sorted(r.sample(range(ndm), r.randint(1, ndm-1))))]
            elif t == "rigidLink": x["constraints"] = [dict(type=t, masterNode=a, slaveNode=b, dofs=list(range(3 if two else 6)))]
            else: x["constraints"] = [dict(type=t, masterNode=a, slaveNodes=[b], plane="XY")]
    if constraints and r.random() < .2 and len(nodes) > 3:
        a, b = r.sample(sorted(nodes), 2); ks = lambda: logu(r, 1e1, 1e5)
        c = dict(id=1, nodeI=a, nodeJ=b, kAxial=ks(), kShear=ks(), kMoment=ks())
        if not two: c.update(kShearZ=ks(), kBendY=ks(), kBendZ=ks())
        x["connectors"] = {"1": c}
    return (model2 if two else model3)(nodes, mem, sup, ld, secs=secs, e=logu(r, 7e4, 2.1e5), nu=r.uniform(.1, .35), **x)
