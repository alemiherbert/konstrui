"""Benchmark cases. Each has a known answer (closed form, published benchmark,
or the independent numpy reference solver), or is marked engine-vs-engine."""
import math
import numpy as np
from model import new_model, fix, pin

E = 200e6          # kN/m^2 (steel)
NU = 0.3
G = E / (2 * (1 + NU))
RHO = 7.85         # t/m^3


def steel(m, rho=RHO, E_=E, nu=NU):
    m["materials"][1] = {"E": E_, "nu": nu, "rho": rho}


def line(m, p0, p1, n, sec=1, start_id=None, vy=None, rel_last=None):
    """Adds n members from p0 to p1 (new nodes), returns node ids."""
    nid0 = max(m["nodes"], default=0) + 1
    ids = []
    for k in range(n + 1):
        p = tuple(np.array(p0, float) + (np.array(p1, float) - np.array(p0, float)) * k / n)
        found = [i for i, q in m["nodes"].items() if np.allclose(q, p, atol=1e-9)]
        if found:
            ids.append(found[0])
        else:
            m["nodes"][nid0] = p
            ids.append(nid0)
            nid0 += 1
    for a, b in zip(ids[:-1], ids[1:]):
        mid = max(m["members"], default=0) + 1
        m["members"][mid] = {"i": a, "j": b, "mat": 1, "sec": sec}
        if vy is not None:
            m["members"][mid]["vy"] = vy
    return ids


def node_at(m, p):
    for i, q in m["nodes"].items():
        if np.allclose(q, p, atol=1e-9):
            return i
    raise KeyError(p)


def D(n, d):
    return lambda r: r["disp"][n][d]


def RX(n, d):
    return lambda r: r["reac"][n][d]


IPE = {"A": 0.00538, "Iy": 8.356e-5, "Iz": 6.04e-6, "J": 2.01e-7, "Avz": 0.00269, "Avy": 0.00314}   # IPE 300-ish
HEB = {"A": 0.0118, "Iy": 1.92e-4, "Iz": 6.75e-5, "J": 1.0e-6, "Avz": 0.00375, "Avy": 0.0090}     # HEB 260-ish
SQ = {"A": 0.01, "Iy": 1e-4, "Iz": 1e-4, "J": 1.6e-4}


# ---------------------------------------------------------------- closed-form beams and frames
def cantilever(n_el=1, L=4.0, P=10.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (L, 0, 0), n_el)
    m["supports"][ids[0]] = fix(0)
    m["nodal"].append((ids[-1], [0, 0, -P, 0, 0, 0]))
    EI = E * 1e-4
    return m, [("tip deflection", D(ids[-1], 2), -P * L ** 3 / (3 * EI)),
               ("tip rotation", D(ids[-1], 4), P * L ** 2 / (2 * EI)),
               ("base moment", RX(ids[0], 4), -P * L)]


def ss_udl(n_el=8, L=8.0, q=12.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (L, 0, 0), n_el)
    m["supports"][ids[0]] = [True, True, True, True, False, False]
    m["supports"][ids[-1]] = [False, True, True, False, False, False]
    for mid in m["members"]:
        m["udl"].append((mid, (0, 0, -q)))
    EI = E * 1e-4
    checks = [("end rotation", D(ids[0], 4), q * L ** 3 / (24 * EI)), ("reaction", RX(ids[0], 2), q * L / 2)]
    if n_el % 2 == 0:
        checks.insert(0, ("mid-span deflection", D(ids[n_el // 2], 2), -5 * q * L ** 4 / (384 * EI)))
    return m, checks


def fixed_udl(n_el=4, L=6.0, q=20.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (L, 0, 0), n_el)
    m["supports"][ids[0]] = fix(0); m["supports"][ids[-1]] = fix(0)
    for mid in m["members"]:
        m["udl"].append((mid, (0, 0, -q)))
    EI = E * 1e-4
    return m, [("mid-span deflection", D(ids[n_el // 2], 2), -q * L ** 4 / (384 * EI)),
               ("end moment", lambda r: abs(r["reac"][ids[0]][4]), q * L * L / 12)]


def propped_udl(n_el=4, L=6.0, q=20.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (L, 0, 0), n_el)
    m["supports"][ids[0]] = fix(0); m["supports"][ids[-1]] = [False, True, True, True, False, False]
    for mid in m["members"]:
        m["udl"].append((mid, (0, 0, -q)))
    return m, [("prop reaction", RX(ids[-1], 2), 3 * q * L / 8), ("fixed-end moment", lambda r: abs(r["reac"][ids[0]][4]), q * L * L / 8)]


def torsion(L=3.0, T=5.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (L, 0, 0), 2)
    m["supports"][ids[0]] = fix(0)
    m["nodal"].append((ids[-1], [0, 0, 0, T, 0, 0]))
    return m, [("twist", D(ids[-1], 3), T * L / (G * 1.6e-4))]


def timoshenko(L=2.0, P=500.0):
    """Short deep cantilever where shear deformation matters (L/d about 3)."""
    m = new_model(); steel(m)
    s = {"A": 0.0135, "Iy": 1.06e-3, "Iz": 2.0e-5, "J": 1e-6, "Avz": 0.0075, "Avy": 0.006}
    m["sections"][1] = s
    ids = line(m, (0, 0, 0), (L, 0, 0), 2)
    m["supports"][ids[0]] = fix(0)
    m["nodal"].append((ids[-1], [0, 0, -P, 0, 0, 0]))
    exact = -(P * L ** 3 / (3 * E * s["Iy"]) + P * L / (G * s["Avz"]))
    return m, [("tip deflection incl. shear", D(ids[-1], 2), exact),
               ("bending part only (Euler-Bernoulli)", lambda r: math.nan, -P * L ** 3 / (3 * E * s["Iy"]))]


def spring_beam(L=6.0, P=40.0, k=5000.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (L, 0, 0), 2)
    m["supports"][ids[0]] = [True, True, True, True, False, False]
    m["supports"][ids[2]] = [False, True, True, False, False, False]
    m["springs"][ids[1]] = [0, 0, k, 0, 0, 0]
    m["nodal"].append((ids[1], [0, 0, -P, 0, 0, 0]))
    EI = E * 1e-4
    return m, [("mid-span deflection on spring", D(ids[1], 2), -P / (k + 48 * EI / L ** 3))]


def gerber(L=5.0, q=10.0):
    """Two-span beam with an internal hinge (moment release): statically determinate."""
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    a = line(m, (0, 0, 0), (2 * L, 0, 0), 4)
    for mid in m["members"]:
        m["udl"].append((mid, (0, 0, -q)))
    # hinge at x = 1.25 L ... use node a[1]? put hinge 2.5 m into span 2 -> node a[3] at 7.5 m
    m["members"][3]["rel"] = {"myj"}
    m["supports"][a[0]] = fix(0)
    m["supports"][a[2]] = [False, True, True, True, False, False]
    m["supports"][a[4]] = [False, True, True, False, False, False]
    # Suspended part between hinge (7.5) and end support (10): R_end = q*2.5/2
    return m, [("end reaction", RX(a[4], 2), q * 2.5 / 2)]


def truss_bridge(n_pan=6, span=18.0, h=3.0, P=30.0):
    m = new_model(); steel(m); m["sections"][1] = {"A": 0.003, "Iy": 1e-5, "Iz": 1e-5, "J": 1e-6}
    bot = [line(m, (span * i / n_pan, 0, 0), (span * i / n_pan, 0, 0), 1)[0] if False else None for i in range(0)]
    nid = 1
    b, t = [], []
    for i in range(n_pan + 1):
        m["nodes"][nid] = (span * i / n_pan, 0, 0); b.append(nid); nid += 1
    for i in range(1, n_pan):
        m["nodes"][nid] = (span * i / n_pan, 0, h); t.append(nid); nid += 1
    mid = 1
    def add(i, j):
        nonlocal mid
        m["members"][mid] = {"i": i, "j": j, "mat": 1, "sec": 1, "type": "truss"}; mid += 1
    for i in range(n_pan):
        add(b[i], b[i + 1])
    for i in range(n_pan - 2):
        add(t[i], t[i + 1])
    for i in range(1, n_pan):
        add(b[i], t[i - 1])                       # verticals
    add(b[0], t[0]); add(t[-1], b[-1])           # end diagonals
    for i in range(1, n_pan - 1):
        if i < n_pan // 2:
            add(t[i - 1], b[i + 1]) if False else add(b[i], t[i])
        else:
            add(t[i - 1], b[i + 1])
    m["supports"][b[0]] = [True, True, True, True, True, True]
    m["supports"][b[-1]] = [False, True, True, True, True, True]
    for n in t:
        m["supports"][n] = [False, True, False, True, True, True]   # keep it planar
    for n in b[1:-1]:
        m["supports"][n] = [False, True, False, True, True, True]
        m["nodal"].append((n, [0, 0, -P, 0, 0, 0]))
    return m, [("support reaction", RX(b[0], 2), P * (n_pan - 1) / 2)]


def space_frame_L(a=3.0, b=2.0, P=10.0):
    """Cantilever bent in plan (L shape): tip load causes bending + torsion."""
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    p = line(m, (0, 0, 0), (a, 0, 0), 2)
    q = line(m, (a, 0, 0), (a, b, 0), 2)
    m["supports"][p[0]] = fix(0)
    m["nodal"].append((q[-1], [0, 0, -P, 0, 0, 0]))
    EI, GJ = E * 1e-4, G * 1.6e-4
    exact = -(P * b ** 3 / (3 * EI) + P * a ** 3 / (3 * EI) + P * b * b * a / GJ)
    return m, [("tip deflection (bending + torsion)", D(q[-1], 2), exact)]


def inclined_rafter(L=6.0, rise=2.0, q=5.0):
    """Sloping simply supported rafter, vertical load per metre along the member."""
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (L, 0, rise), 4)
    m["supports"][ids[0]] = [True, True, True, True, False, False]
    m["supports"][ids[-1]] = [False, True, True, False, False, False]
    s = math.hypot(L, rise)
    for mid in m["members"]:
        m["udl"].append((mid, (0, 0, -q)))
    return m, [("vertical reaction", RX(ids[0], 2), q * s / 2)]


# ---------------------------------------------------------------- second order
def pdelta_column(P_ratio=0.3, n_el=4, L=5.0, H=1.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (0, 0, L), n_el)
    m["supports"][ids[0]] = fix(0)
    EI = E * 1e-4
    Pcr = math.pi ** 2 * EI / (4 * L * L)
    P = P_ratio * Pcr
    m["nodal"].append((ids[-1], [H, 0, -P, 0, 0, 0]))
    k = math.sqrt(P / EI)
    exact = H / (P * k) * (math.tan(k * L) - k * L)
    return m, [("tip drift", D(ids[-1], 0), exact), ("first-order drift (for scale)", lambda r: math.nan, H * L ** 3 / (3 * EI))]


def pdelta_portal(n_el=1, h=4.0, L=6.0, P=1500.0, H=20.0):
    m = new_model(); steel(m); m["sections"][1] = dict(HEB)
    c1 = line(m, (0, 0, 0), (0, 0, h), n_el, vy=(0, 1, 0))
    c2 = line(m, (L, 0, 0), (L, 0, h), n_el, vy=(0, 1, 0))
    bm = line(m, (0, 0, h), (L, 0, h), n_el)
    m["supports"][c1[0]] = fix(0); m["supports"][c2[0]] = fix(0)
    for n in m["nodes"]:
        if n not in m["supports"]:
            m["supports"][n] = [False, True, False, True, False, True]
    m["nodal"] += [(c1[-1], [H, 0, -P, 0, 0, 0]), (c2[-1], [0, 0, -P, 0, 0, 0])]
    return m, [("sway", D(c1[-1], 0), None)]


# ---------------------------------------------------------------- buckling
def euler(kind="pinned", n_el=4, L=5.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (0, 0, L), n_el)
    EI = E * 1e-4
    if kind == "pinned":
        m["supports"][ids[0]] = [True, True, True, False, False, True]
        m["supports"][ids[-1]] = [True, True, False, False, False, False]
        Pcr = math.pi ** 2 * EI / L ** 2
    elif kind == "cantilever":
        m["supports"][ids[0]] = fix(0)
        Pcr = math.pi ** 2 * EI / (4 * L ** 2)
    else:
        m["supports"][ids[0]] = fix(0)
        m["supports"][ids[-1]] = [True, True, False, True, True, True]
        Pcr = 4 * math.pi ** 2 * EI / L ** 2
    m["nodal"].append((ids[-1], [0, 0, -1.0, 0, 0, 0]))
    return m, [("critical load factor", lambda r: r[0], Pcr)]


# ---------------------------------------------------------------- modal
def modal_cantilever(n_el=10, L=4.0):
    m = new_model(); steel(m); m["sections"][1] = dict(SQ)
    ids = line(m, (0, 0, 0), (L, 0, 0), n_el)
    planar(m)
    m["supports"][ids[0]] = fix(0)
    EI, mu = E * 1e-4, RHO * 0.01
    f = lambda b: b ** 2 / (2 * math.pi) * math.sqrt(EI / (mu * L ** 4))
    return m, [("f1", lambda r: r[0], f(1.875104)), ("f2", lambda r: r[1], f(4.694091)),
               ("f3", lambda r: r[2], f(7.854757))]


def planar(m):
    """Keep a beam along x in the x-z plane: only uz, ry (and ux) move."""
    for n in m["nodes"]:
        m["supports"][n] = [False, True, False, True, False, True]


def modal_ss(n_el=10, L=6.0):
    m = new_model(); steel(m)
    m["sections"][1] = {"A": 0.01, "Iy": 1e-4, "Iz": 4e-4, "J": 1.6e-4}
    ids = line(m, (0, 0, 0), (L, 0, 0), n_el)
    planar(m)
    m["supports"][ids[0]] = [True, True, True, True, False, True]
    m["supports"][ids[-1]] = [False, True, True, True, False, True]
    EI, mu = E * 1e-4, RHO * 0.01
    f = lambda n: n * n * math.pi / (2 * L * L) * math.sqrt(EI / mu)
    return m, [("f1", lambda r: r[0], f(1)), ("f2", lambda r: r[1], f(2)), ("f3", lambda r: r[2], f(3))]


def shear_building(n=3, h=3.5, mass=50.0):
    """Lumped floor masses on massless, axially rigid columns with rigid beams: exact chain."""
    m = new_model(); steel(m, rho=0.0)
    m["sections"][1] = {"A": 10.0, "Iy": 2e-4, "Iz": 2e-4, "J": 1e-2}      # columns
    m["sections"][2] = {"A": 10.0, "Iy": 10.0, "Iz": 10.0, "J": 10.0}       # rigid beam
    for k in range(n):
        a = line(m, (0, 0, h * k), (0, 0, h * (k + 1)), 1)
        b = line(m, (6, 0, h * k), (6, 0, h * (k + 1)), 1)
        c = line(m, (0, 0, h * (k + 1)), (6, 0, h * (k + 1)), 1, sec=2)
        m["masses"][a[-1]] = mass / 2; m["masses"][b[-1]] = mass / 2
    for nd, p in m["nodes"].items():
        if p[2] == 0:
            m["supports"][nd] = fix(0)
        else:
            m["supports"][nd] = [False, True, False, True, False, True]   # planar sway only
    kst = 2 * 12 * E * 2e-4 / h ** 3
    K = np.zeros((n, n))
    for i in range(n):
        K[i, i] += kst
        if i + 1 < n:
            K[i, i] += kst; K[i, i + 1] -= kst; K[i + 1, i] -= kst
    w2 = np.sort(np.linalg.eigvalsh(K / mass))
    fs = np.sqrt(w2) / (2 * math.pi)
    return m, [(f"f{i+1}", (lambda i: lambda r: r[i])(i), fs[i]) for i in range(n)]


# ---------------------------------------------------------------- plates and shells
def square_plate(N=8, a=4.0, t=0.04, q=10.0, edge="simple"):
    """Square plate, uniform pressure. Kirchhoff (thin) answer from Timoshenko & Woinowsky-Krieger."""
    m = new_model()
    Ec, nu = 30e6, 0.3
    m["materials"][1] = {"E": Ec, "nu": nu, "rho": 0.0}
    nid = {}
    for i in range(N + 1):
        for j in range(N + 1):
            nid[(i, j)] = len(nid) + 1
            m["nodes"][nid[(i, j)]] = (a * i / N, a * j / N, 0.0)
    for i in range(N):
        for j in range(N):
            qid = len(m["quads"]) + 1
            m["quads"][qid] = {"nodes": [nid[(i, j)], nid[(i + 1, j)], nid[(i + 1, j + 1)], nid[(i, j + 1)]], "mat": 1, "t": t}
            m["pressure"].append((qid, q))
    for (i, j), n in nid.items():
        r = [True, True, False, False, False, True]          # bending only: no membrane, no drilling
        if i in (0, N) or j in (0, N):
            r[2] = True
            if edge == "clamped":
                r[3] = r[4] = True
        m["supports"][n] = r
    D = Ec * t ** 3 / (12 * (1 - nu * nu))
    coef = 0.00406235 if edge == "simple" else 0.00126532
    c = nid[(N // 2, N // 2)]
    return m, [("centre deflection", D_(c, 2), -coef * q * a ** 4 / D)]


def D_(n, d):
    return lambda r: r["disp"][n][d]


def scordelis_lo(N=8):
    """Scordelis-Lo roof, quarter model (MacNeal & Harder 1985). Reference 0.3024 at free-edge mid-span."""
    m = new_model()
    m["materials"][1] = {"E": 4.32e8, "nu": 0.0, "rho": 0.0}
    R, L2, th, t, w = 25.0, 25.0, math.radians(40), 0.25, 90.0
    nid = {}
    for i in range(N + 1):
        for j in range(N + 1):
            x = L2 * i / N
            a = th * j / N
            nid[(i, j)] = len(nid) + 1
            m["nodes"][nid[(i, j)]] = (x, R * math.sin(a), R * math.cos(a))
    loads = {}
    for i in range(N):
        for j in range(N):
            ns = [nid[(i, j)], nid[(i + 1, j)], nid[(i + 1, j + 1)], nid[(i, j + 1)]]
            qid = len(m["quads"]) + 1
            m["quads"][qid] = {"nodes": ns, "mat": 1, "t": t}
            P = [np.array(m["nodes"][n]) for n in ns]
            area = 0.5 * np.linalg.norm(np.cross(P[2] - P[0], P[3] - P[1]))
            for n in ns:
                loads[n] = loads.get(n, 0.0) + w * area / 4
    for n, f in loads.items():
        m["nodal"].append((n, [0, 0, -f, 0, 0, 0]))
    for (i, j), n in nid.items():
        r = [False] * 6
        if i == 0:           # rigid diaphragm
            r[1] = r[2] = True
        if i == N:           # symmetry plane normal to x
            r[0] = r[4] = r[5] = True
        if j == 0:           # crown symmetry, plane normal to y
            r[1] = r[3] = r[5] = True
        if any(r):
            m["supports"][n] = r
    return m, [("free-edge mid-span vertical deflection", D_(nid[(N, N)], 2), -0.3024)]
