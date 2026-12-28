"""3D frames with joints that turn freely: which analyses solve them, and whether the answers are right.

Linear and vibration are judged by the matrices of free_joints.py; buckling and P-Delta by OpenSees, where each free
turn is held by one spring (it carries nothing). Members are cut in 8 for those two. Twist is made stiff there, because
the engine lets the axial force soften the twist of a member and OpenSees does not."""
import os
for v in ("OMP_NUM_THREADS", "OPENBLAS_NUM_THREADS", "MKL_NUM_THREADS"): os.environ.setdefault(v, "1")
import json, random, re, sys
from collections import Counter
from multiprocessing import Pool
import numpy as np
from kengine import Engine, EngineError
from free_joints import frame, Judge
from mesh import strip, subdivide
from run_second import ops_buckling, ops_pdelta, extrapolate
MOVES = ("ux", "uy", "uz"); TURNS = ("rx", "ry", "rz")

def scaled(m, f):
    m = json.loads(json.dumps(m))
    for l in m["loads"]:
        for k in l["data"]:
            if k[0] in "fmq" and isinstance(l["data"][k], (int, float)): l["data"][k] *= f
    return m
def held(m, j):
    """the frame with one twisting spring to the ground about the axis of each free turn, for OpenSees"""
    m = json.loads(json.dumps(m)); c = m.setdefault("connectors", {})
    for n, v in j.holds():
        g = max(q["id"] for q in m["nodes"].values())+1; p = m["nodes"][str(n)]; m["nodes"][str(g)] = dict(id=g, **{k: p[k]+.5*float(x) for k, x in zip("xyz", v)}); m["supports"][str(g)] = dict(nodeId=g, **{k: True for k in ("rx", "ry", "rz", "rrx", "rry", "rrz")})
        c[str(len(c)+1)] = dict(id=len(c)+1, nodeI=g, nodeJ=n, kAxial=0., kShear=0., kShearZ=0., kMoment=1e3, kBendY=0., kBendZ=0.)
    return m
def off(got, ref):
    size = max(abs(x) for u in ref.values() for x in u[:3]); return max(abs(a-b) for n in ref for a, b in zip(got[n][:3], ref[n][:3]))/size

def one(seed):
    eng = Engine(); m = frame(seed); j = Judge(m); row = dict(seed=seed, sound=bool(j.sound), turns=j.turns.shape[1], lone=bool(j.lone())); rng = random.Random(seed); mass = {n["id"]: rng.uniform(1, 20) for n in m["nodes"].values()}
    q = dict(m, loads=[], masses=dict(nodal=[dict(nodeId=n, mass=v) for n, v in mass.items()]))
    def ask(name, meth, inp, **o):
        try: r = eng.call(meth, inp, **o); row[name] = "ok" if r.get("converged", True) else "not converged"; return r
        except EngineError as x: row[name] = re.sub(r"\d+(\.\d+)?(e[+-]?\d+)?", "#", str(x))[17:140]
    moves = lambda d: {x["nodeId"]: [x[k] for k in MOVES] for x in d}
    r = ask("linear", "linear3d", m)
    if r and j.sound: row["linear off"] = off(moves(r["displacements"]), j.u)
    r = ask("vibration", "modal3d", dict(solver=q, densities={"1": 0.}), numModes=4)
    if r and j.sound: w = j.frequencies(mass); row["vibration off"] = max(abs(a["frequency"]/b-1) for a, b in zip(r["modes"], w))
    for s in m["sections"].values(): s["j"] = 20*(s["iy"]+s["iz"])
    fine = strip(subdivide(m, 8, 3)); r = ask("buckling", "buckling3d", fine, numModes=1); lam = r["modes"][0]["loadFactor"] if r else 1.
    small = min(1., .4*lam); p = ask("P-Delta", "pdelta3d", scaled(fine, small), maxIter=100, tolerance=1e-9); ask("large displacement", "corotational3d", scaled(m, .05*min(lam, 1.)), maxIter=60, tolerance=1e-7, nIncrements=4)
    if j.sound and j.turns.shape[1] and seed % 3 == 0:            # OpenSees is slow at this size: every third frame
        h = held(m, Judge(m))
        if r: a, b = (ops_buckling(h, 3, n, s=1e-3)[0] for n in (8, 16)); row["buckling off"] = abs(lam/extrapolate(a, b)-1)
        if p and row["P-Delta"] == "ok": s = scaled(h, small); a, b = (ops_pdelta(s, 3, n)["disp"] for n in (8, 16)); u = moves(p["results"]["displacements"]); row["P-Delta off"] = off(u, {n: extrapolate(list(a[n]), list(b[n])) for n in m_ids(m)})
    return row
def m_ids(m): return [n["id"] for n in m["nodes"].values()]

if __name__ == "__main__":
    n = int(sys.argv[1]) if len(sys.argv) > 1 else 240
    with Pool(4) as p: R = p.map(one, range(n), chunksize=2)
    json.dump(R, open("results/free_joints.json", "w")); S = [r for r in R if r["sound"]]; L = [r for r in S if r["lone"]]; T = [r for r in S if not r["lone"]]; A = ("linear", "P-Delta", "buckling", "vibration", "large displacement")
    print(f"{n} frames: {len(S)} sound, {sum(r['turns'] > 0 for r in S)} of them with free joints; in {len(T)} some joints turn together, as the two ends of a column that spins")
    for a in A: print(f"{a:19s} solved {sum(r[a] == 'ok' for r in L)} of {len(L)} sound frames whose joints turn by themselves", *(f"\n{'':22s}{c} x {k}" for k, c in Counter(r[a] for r in L if r[a] != "ok").most_common(6)))
    print("joints that turn together:", {a: f"{sum(r[a] == 'ok' for r in T)} of {len(T)} solved" for a in A}); bad = [r for r in R if not r["sound"]]; print("frames that can move:", {a: f"{sum(r[a] == 'ok' for r in bad)} of {len(bad)} solved" for a in A})
    for a in A[:4]:
        v = sorted((r[a+" off"], r["seed"]) for r in S if a+" off" in r)
        if v: print(f"{a:19s} {len(v):4d} answers compared, off by {np.median([x for x, _ in v]):.0e} in the middle, {v[-1][0]:.0e} at worst (seed {v[-1][1]})")
