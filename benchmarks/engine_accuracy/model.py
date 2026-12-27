"""Neutral model used by every engine adapter.

Axes: global Z is up. Units: m, kN, kN/m^2 (E), t (mass), t/m^3 (density), s.
A member's local x runs from node i to node j; local y is the member's `vy`
vector made square to x (default: horizontal, so local z points up on beams);
Iy is bending about local y, Iz about local z.  `Avz` is the shear area for
shear along local z (pairs with Iy), `Avy` for shear along local y (pairs with Iz).
"""
from __future__ import annotations
import copy
import numpy as np


def new_model():
    return {
        "nodes": {},       # id -> (x, y, z)
        "materials": {},   # id -> {E, nu, rho}
        "sections": {},    # id -> {A, Iy, Iz, J, Avy?, Avz?}
        "members": {},     # id -> {i, j, mat, sec, type: frame|truss, vy?, rel?: set of myi,myj,mzi,mzj}
        "supports": {},    # node -> [6 bools]  ux uy uz rx ry rz
        "springs": {},     # node -> [6 stiffness or 0]
        "nodal": [],       # (node, [Fx Fy Fz Mx My Mz])
        "udl": [],         # (member, (qx, qy, qz)) global, per metre of member
        "quads": {},       # id -> {nodes: [4], mat, t}
        "pressure": [],    # (quad, p)  p along -Z for horizontal plates (kN/m^2, "downward")
        "masses": {},      # node -> t (translational, all directions)
    }


def local_axes(model, mid):
    m = model["members"][mid]
    pi = np.array(model["nodes"][m["i"]], float)
    pj = np.array(model["nodes"][m["j"]], float)
    x = pj - pi
    L = np.linalg.norm(x)
    x = x / L
    vy = m.get("vy")
    if vy is None:
        if abs(x[2]) > 1 - 1e-9:      # vertical: local y along global Y
            vy = np.array([0.0, 1.0, 0.0])
        else:                          # local y horizontal, local z upward
            vy = np.cross([0.0, 0.0, 1.0], x)
    vy = np.array(vy, float)
    y = vy - np.dot(vy, x) * x
    y /= np.linalg.norm(y)
    z = np.cross(x, y)
    return np.vstack([x, y, z]), L


def fix(node):
    return [True] * 6


def pin(node):
    return [True, True, True, False, False, False]


def copy_model(m):
    return copy.deepcopy(m)


def truss_only_nodes(model):
    """Nodes touched only by truss members (their rotations have no stiffness)."""
    touched_frame, touched = set(), set()
    for m in model["members"].values():
        for n in (m["i"], m["j"]):
            touched.add(n)
            if m.get("type", "frame") == "frame":
                touched_frame.add(n)
    for q in model["quads"].values():
        touched_frame.update(q["nodes"])
    return touched - touched_frame
