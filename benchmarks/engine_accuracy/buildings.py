"""Building models with no closed form. Judged against the independent numpy
reference (exact for Euler-Bernoulli / Timoshenko frames) and engine to engine."""
import math
import numpy as np
from model import new_model, fix
from cases import steel, IPE, HEB

COL = dict(HEB)
BEAM = dict(IPE)
BRACE = {"A": 0.0025, "Iy": 1e-6, "Iz": 1e-6, "J": 1e-7}


def grid_building(nx=2, ny=2, ns=3, bay_x=6.0, bay_y=5.0, h=3.5, q=25.0, wind=10.0, rotate_cols=True,
                  shear=False, brace=False, pinned_beams=False, setback=None, slope_roof=0.0, lshape=False):
    m = new_model(); steel(m)
    m["sections"][1] = dict(COL); m["sections"][2] = dict(BEAM); m["sections"][3] = dict(BRACE)
    if not shear:
        for s in (1, 2):
            m["sections"][s].pop("Avy", None); m["sections"][s].pop("Avz", None)
    nid = {}
    def present(i, j, k):
        if lshape and i > nx // 2 and j > ny // 2:
            return False
        if setback and k > setback[0] and (i > nx - setback[1]):
            return False
        return True
    def node(i, j, k):
        key = (i, j, k)
        if key not in nid:
            z = h * k
            if slope_roof and k == ns:
                z += slope_roof * i / nx
            nid[key] = len(nid) + 1
            m["nodes"][nid[key]] = (bay_x * i, bay_y * j, z)
        return nid[key]
    mid = [0]
    def mem(a, b, sec, **kw):
        mid[0] += 1
        m["members"][mid[0]] = {"i": a, "j": b, "mat": 1, "sec": sec, **kw}
        return mid[0]
    for k in range(ns):
        for i in range(nx + 1):
            for j in range(ny + 1):
                if present(i, j, k + 1):
                    vy = (1, 0, 0) if (rotate_cols and (i + j) % 2) else (0, 1, 0)
                    mem(node(i, j, k), node(i, j, k + 1), 1, vy=vy)
    for k in range(1, ns + 1):
        for i in range(nx + 1):
            for j in range(ny + 1):
                for (di, dj) in ((1, 0), (0, 1)):
                    i2, j2 = i + di, j + dj
                    if i2 <= nx and j2 <= ny and present(i, j, k) and present(i2, j2, k):
                        kw = {"rel": {"myi", "myj", "mzi", "mzj"}} if pinned_beams else {}
                        b = mem(node(i, j, k), node(i2, j2, k), 2, **kw)
                        m["udl"].append((b, (0, 0, -q)))
    if brace:
        for k in range(ns):
            for (i, j, i2, j2) in ((0, 0, 1, 0), (0, ny, 1, ny), (0, 0, 0, 1), (nx, 0, nx, 1)):
                if all(present(*x, k + 1) for x in ((i, j), (i2, j2))):
                    mem(node(i, j, k), node(i2, j2, k + 1), 3, type="truss")
                    mem(node(i2, j2, k), node(i, j, k + 1), 3, type="truss")
    for (i, j, k), n in nid.items():
        if k == 0:
            m["supports"][n] = fix(0)
        elif i == 0:
            m["nodal"].append((n, [wind * k / ns, 0.3 * wind * k / ns, 0, 0, 0, 0]))
    return m


BUILDINGS = {
    "B1 3-storey 2x2 bays": dict(nx=2, ny=2, ns=3),
    "B2 10-storey 5x4 bays": dict(nx=5, ny=4, ns=10),
    "B3 L-shaped 6-storey with set-back and sloped roof": dict(nx=4, ny=4, ns=6, lshape=True, setback=(4, 1), slope_roof=1.5),
    "B4 braced 8-storey, pinned beams, X-bracing, no floor diaphragm": dict(nx=3, ny=3, ns=8, brace=True, pinned_beams=True),
    "B5 10-storey 5x4 with shear deformation": dict(nx=5, ny=4, ns=10, shear=True),
    "B6 20-storey 10x10 bays (large)": dict(nx=10, ny=10, ns=20),
}


def slab_frame(nmesh=8, bay=6.0, h=3.5, t=0.2, p=8.0):
    """One storey, 2x2 bays, columns + edge/internal beams + shell slab (quads) with pressure."""
    m = new_model(); steel(m)
    m["materials"][2] = {"E": 30e6, "nu": 0.2, "rho": 2.5}
    m["sections"][1] = dict(COL); m["sections"][2] = dict(BEAM)
    for s in (1, 2):
        m["sections"][s].pop("Avy", None); m["sections"][s].pop("Avz", None)
    L = 2 * bay
    N = 2 * nmesh
    nid = {}
    for i in range(N + 1):
        for j in range(N + 1):
            nid[(i, j)] = len(nid) + 1
            m["nodes"][nid[(i, j)]] = (L * i / N, L * j / N, h)
    qid = 0
    for i in range(N):
        for j in range(N):
            qid += 1
            m["quads"][qid] = {"nodes": [nid[(i, j)], nid[(i + 1, j)], nid[(i + 1, j + 1)], nid[(i, j + 1)]], "mat": 2, "t": t}
            m["pressure"].append((qid, p))
    mid = 0
    for i in range(N + 1):
        for j in range(N + 1):
            if i % nmesh == 0 and j % nmesh == 0:
                b = len(m["nodes"]) + 1
                m["nodes"][b] = (L * i / N, L * j / N, 0.0)
                m["supports"][b] = fix(0)
                mid += 1
                m["members"][mid] = {"i": b, "j": nid[(i, j)], "mat": 1, "sec": 1}
    for i in range(N + 1):
        for j in range(N + 1):
            if i % nmesh == 0 and j < N:
                mid += 1; m["members"][mid] = {"i": nid[(i, j)], "j": nid[(i, j + 1)], "mat": 1, "sec": 2}
            if j % nmesh == 0 and i < N:
                mid += 1; m["members"][mid] = {"i": nid[(i, j)], "j": nid[(i + 1, j)], "mat": 1, "sec": 2}
    return m, nid[(nmesh // 2, nmesh // 2)]
