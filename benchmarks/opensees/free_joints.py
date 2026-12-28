"""Random 3D frames whose joints may turn freely, and a judge for them written apart from both programs.

Judge: member matrices with the releases condensed out, in numpy. The null space of the free stiffness says what can
move without cost. A frame is sound when every such movement is a turning of joints that moves no joint from its
place, and that the loads do not drive: then movements, reactions and member forces have one answer."""
import math, random
import numpy as np
from cases_linear import *

def frame(seed):
    """columns, beams, a frame out of the plane sometimes, and one to three braces; pinned feet, released ends, rolls"""
    while True:
        m = _frame(seed); p = [tuple(n[c] for c in "xyz") for n in m["nodes"].values()]
        if min(math.dist(a, b) for i, a in enumerate(p) for b in p[:i]) > .3: return m
        seed += 1000000
def _frame(seed):
    r = random.Random(900000+seed); U = r.uniform; grid = r.random() < .5; R = (lambda a: float(round(a))) if grid else (lambda a: a)
    S = {}; X = {}; E = []; feet = []; tops = []
    for i in (1, 2, 3): b, h = U(.06, .4), U(.06, .5); S[str(i)] = dict(id=i, a=b*h*.6, iz=h*b**3/12*.7, iy=b*h**3/12*.7, j=U(.02, .8)*(b*h**3+h*b**3)/12)
    def node(*p): X[len(X)+1] = p; return len(X)
    H = R(U(3, 5))
    for i in range(r.randint(2, 4)):
        f = node(R(U(3, 6))*i, 0., 0.); t = node(X[f][0], 0., H); feet.append(f); tops.append(t); E.append((f, t, 1))
        if i: E.append((tops[-2], t, 2))
    if r.random() < .5:
        q = r.choice(tops); p = node(X[q][0], R(U(2, 5)), H if r.random() < .5 else R(U(2, 6))+.5); E.append((q, p, 2))
        if r.random() < .6: f = node(*X[p][:2], 0.); feet.append(f); E.append((f, p, 1))
    for _ in range(r.randint(1, 3)):
        t = r.choice(tops); f = r.choice(feet) if r.random() < .3 else node(X[t][0]+R(U(-4, 4)), R(r.choice([U(-4, 4), 0.])), 0.)
        if f not in feet: feet.append(f)
        if math.dist(X[f], X[t]) > .5 and not any({f, t} == {a, b} for a, b, _ in E): E.append((f, t, 3))
    M = []
    for a, b, k in E:
        o = {}; t = r.random()
        if r.random() < .35: o["rollAngle"] = r.choice([90., 180., 270., -90., U(-180, 180), 45.])
        if k == 3 and t < .2: o["type"] = "truss"
        elif k == 3 and t < .75: o.update({"release"+c: True for c in ("MyStart", "MzStart", "MyEnd", "MzEnd")})
        elif t < .35: o.update({"release"+c: True for c in ("MyStart", "MzStart", "MyEnd", "MzEnd") if r.random() < .5})
        M.append((*((b, a) if r.random() < .5 else (a, b)), str(k), o))
    used = {n for a, b, _ in E for n in (a, b)}
    m = model3({n: p for n, p in X.items() if n in used}, [(a, b, "A", o) for a, b, _, o in M], {f: r.choice(["111111", "111000", "111000", "111100", "111010", "111001"]) for f in feet if f in used}, [])
    m["sections"] = S; m["materials"] = {"1": dict(id=1, e=200000.0, nu=0.3)}
    for e, (_, _, k, _) in zip(m["elements"].values(), M): e.update(sectionId=int(k), materialId=1)
    m["loads"] = [nodal(t, U(-20, 20), U(-20, 20), -U(100, 400)) for t in tops]+[udl(e["id"], U(-8, 8), U(-8, 8)) for e in m["elements"].values() if e["type"] == "frame" and r.random() < .25]
    return m

def axes(m, e):
    a, b = (np.array([m["nodes"][str(e[k])][c] for c in "xyz"], float) for k in ("nodeI", "nodeJ")); L = np.linalg.norm(b-a); x = (b-a)/L
    if e.get("localYx") is not None: z = np.cross(x, [e["localYx"], e["localYy"], e["localYz"]])
    else: up = np.array([1., 0, 0]) if abs(x[2]) > .999 else np.array([0, 0, 1.]); z = up-(up@x)*x
    z /= np.linalg.norm(z); y = np.cross(z, x); q = math.radians(e.get("rollAngle") or 0.); c, s = math.cos(q), math.sin(q)
    return x, c*y+s*z, c*z-s*y, L

class Judge:
    """sound: is there one answer?  u: the movements of each joint.  turns: the free turns, a column each."""
    def __init__(self, m):
        self.at = {n["id"]: 6*i for i, n in enumerate(m["nodes"].values())}; N = 6*len(self.at); K = np.zeros((N, N)); P = np.zeros(N)
        for e in m["elements"].values():
            s, mt = m["sections"][str(e["sectionId"])], m["materials"][str(e["materialId"])]; E = mt["e"]*1e3; G = E/2/(1+mt["nu"]); x, y, z, L = axes(m, e); T = np.kron(np.eye(4), np.array([x, y, z])); k = np.zeros((12, 12)); f = np.zeros(12)
            for a, v in ((0, E*s["a"]/L), (3, G*s["j"]/L)): k[a, a] = k[a+6, a+6] = v; k[a, a+6] = k[a+6, a] = -v
            for w, t, I, g in ((1, 5, s["iz"], L), (2, 4, s["iy"], -L)): q = [w, t, w+6, t+6]; k[np.ix_(q, q)] += E*I/L**3*np.array([[12, 6*g, -12, 6*g], [6*g, 4*g*g, -6*g, 2*g*g], [-12, -6*g, 12, -6*g], [6*g, 2*g*g, -6*g, 4*g*g]])
            for l in m["loads"]:
                if l["type"] == "distributed" and l["data"]["elementId"] == e["id"]: qy, qz = l["data"]["qYI"], l["data"]["qZI"]; f += L/2*np.array([0, qy, qz, 0, -qz*L/6, qy*L/6, 0, qy, qz, 0, qz*L/6, -qy*L/6])
            rel = [3, 4, 5, 9, 10, 11] if e["type"] == "truss" else [q+o for o, w in ((3, "Start"), (9, "End")) for q, c in enumerate(("T", "My", "Mz")) if e.get("release"+c+w)]
            if rel:
                s = [i for i in range(12) if i not in rel]; C = np.linalg.pinv(k[np.ix_(rel, rel)], rcond=1e-12); B = k[np.ix_(s, rel)]@C
                k2, f2 = np.zeros((12, 12)), np.zeros(12); k2[np.ix_(s, s)] = k[np.ix_(s, s)]-B@k[np.ix_(rel, s)]; f2[s] = f[s]-B@f[rel]; k, f = k2, f2
            d = [self.at[e[n]]+q for n in ("nodeI", "nodeJ") for q in range(6)]; K[np.ix_(d, d)] += T.T@k@T; P[d] += T.T@f
        for l in m["loads"]:
            if l["type"] == "nodal": a = self.at[l["data"]["nodeId"]]; P[a:a+6] += [l["data"][c] for c in ("fx", "fy", "fz", "mx", "my", "mz")]
        held = {self.at[s["nodeId"]]+q for s in m["supports"].values() for q, c in enumerate(("rx", "ry", "rz", "rrx", "rry", "rrz")) if s[c]}; self.free = fr = np.array([i for i in range(N) if i not in held]); self.K = K = K[np.ix_(fr, fr)]
        d = np.sqrt(np.diag(K).clip(0)); low = 1e-5*d.max(); joint = fr//3           # one scale for the three movements, and for the three turns, of a joint
        for j in set(joint): d[joint == j] = max(d[joint == j].max(), low)
        w, V = np.linalg.eigh(K/np.outer(d, d)); null = w < 1e-11*w[-1]; Z = V[:, null]/d[:, None]; self.turns = np.zeros((N, 0)); self.sound = True
        if null.any():
            U, s, _ = np.linalg.svd(Z, full_matrices=False); U = U[:, s > 1e-9*s[0]]; self.turns = np.zeros((N, U.shape[1])); self.turns[fr] = U
            self.sound = abs(U[fr % 6 < 3]).max() < 1e-7 and abs(U.T@P[fr]).max() < 1e-9*abs(P).max()
        u = np.zeros(N); u[fr] = V[:, ~null]@((V[:, ~null].T@(P[fr]/d))/w[~null])/d; self.u = {n: u[a:a+6] for n, a in self.at.items()}
    def holds(self):
        """[(joint, axis)]: one spring for each free turn, so that joints which turn together are held once"""
        Z = self.turns; out = []
        while Z.shape[1]:
            n, a = max(self.at.items(), key=lambda q: np.linalg.norm(Z[q[1]+3:q[1]+6])); v = np.linalg.svd(Z[a+3:a+6])[0][:, 0]; out.append((n, v)); Z = Z@np.linalg.svd((v@Z[a+3:a+6])[None, :])[2][1:].T
        return out
    def lone(self):
        """does every free turn belong to one joint, or do some joints turn together, as the ends of a column that spins?"""
        return sum(np.linalg.matrix_rank(self.K_turn(a)) < len(self.K_turn(a)) and len(self.K_turn(a))-np.linalg.matrix_rank(self.K_turn(a)) for a in self.at.values()) == self.turns.shape[1]
    def K_turn(self, a):
        q = [i for i, g in enumerate(self.free) if a+3 <= g < a+6]; return self.K[np.ix_(q, q)]/max(np.diag(self.K)[q].max(), 1e-300) if q else np.zeros((0, 0))
    def frequencies(self, mass):
        """joint masses only: K with the turns condensed out, against a diagonal M"""
        t, r = self.free % 6 < 3, self.free % 6 >= 3; K = self.K; Kc = K[np.ix_(t, t)]-K[np.ix_(t, r)]@np.linalg.pinv(K[np.ix_(r, r)], rcond=1e-11, hermitian=True)@K[np.ix_(r, t)]
        ids = {a: n for n, a in self.at.items()}; M = np.sqrt([mass[ids[g//6*6]] for g in self.free[t]]); return np.sqrt(np.linalg.eigvalsh(Kc/np.outer(M, M)).clip(0))/2/math.pi
