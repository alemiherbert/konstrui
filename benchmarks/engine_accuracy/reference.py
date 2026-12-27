"""Independent reference: a plain numpy direct-stiffness 3D frame solver.

Exact for prismatic Euler-Bernoulli (or Timoshenko, when shear areas are given)
members under nodal loads and uniform member loads. No shells. Used as the
'right answer' for frame buildings that have no closed form.
"""
import numpy as np
import scipy.sparse as sp
import scipy.sparse.linalg as spla
from model import local_axes, truss_only_nodes


def k_local(E, G, s, L, truss=False):
    k = np.zeros((12, 12))
    A, Iy, Iz, J = s["A"], s["Iy"], s["Iz"], s["J"]
    ea = E * A / L
    k[0, 0] = k[6, 6] = ea
    k[0, 6] = k[6, 0] = -ea
    if truss:
        return k
    gj = G * J / L
    k[3, 3] = k[9, 9] = gj
    k[3, 9] = k[9, 3] = -gj
    # bending about local z (v, rz): shear along y -> Avy
    py = 12 * E * Iz / (G * s["Avy"] * L * L) if s.get("Avy") else 0.0
    a = E * Iz / (L ** 3 * (1 + py))
    for (r, c, v) in [(1, 1, 12), (1, 5, 6 * L), (1, 7, -12), (1, 11, 6 * L), (5, 5, (4 + py) * L * L),
                      (5, 7, -6 * L), (5, 11, (2 - py) * L * L), (7, 7, 12), (7, 11, -6 * L), (11, 11, (4 + py) * L * L)]:
        k[r, c] = k[c, r] = v * a
    pz = 12 * E * Iy / (G * s["Avz"] * L * L) if s.get("Avz") else 0.0
    b = E * Iy / (L ** 3 * (1 + pz))
    for (r, c, v) in [(2, 2, 12), (2, 4, -6 * L), (2, 8, -12), (2, 10, -6 * L), (4, 4, (4 + pz) * L * L),
                      (4, 8, 6 * L), (4, 10, (2 - pz) * L * L), (8, 8, 12), (8, 10, 6 * L), (10, 10, (4 + pz) * L * L)]:
        k[r, c] = k[c, r] = v * b
    return k


def f_local_udl(q, L, truss=False):
    qx, qy, qz = q
    f = np.zeros(12)
    f[0] = f[6] = qx * L / 2
    f[1] = f[7] = qy * L / 2
    f[2] = f[8] = qz * L / 2
    if not truss:
        f[5], f[11] = qy * L * L / 12, -qy * L * L / 12
        f[4], f[10] = -qz * L * L / 12, qz * L * L / 12
    return f


REL = {"myi": 4, "mzi": 5, "myj": 10, "mzj": 11, "ti": 3, "tj": 9}


def condense(k, f, rel):
    idx = sorted(REL[r] for r in rel)
    if not idx:
        return k, f
    keep = [i for i in range(12) if i not in idx]
    krr = k[np.ix_(idx, idx)]
    kkr = k[np.ix_(keep, idx)]
    kc = np.zeros_like(k)
    fc = np.zeros_like(f)
    kc[np.ix_(keep, keep)] = k[np.ix_(keep, keep)] - kkr @ np.linalg.solve(krr, kkr.T)
    fc[keep] = f[keep] - kkr @ np.linalg.solve(krr, f[idx])
    return kc, fc


def solve(model):
    nodes = sorted(model["nodes"])
    pos = {n: i for i, n in enumerate(nodes)}
    ndof = 6 * len(nodes)
    rows, cols, vals = [], [], []
    F = np.zeros(ndof)
    member_data = {}
    udl = {}
    for mid, q in model["udl"]:
        udl[mid] = np.array(udl.get(mid, np.zeros(3))) + np.array(q)
    for mid, m in model["members"].items():
        mat = model["materials"][m["mat"]]
        E = mat["E"]
        G = E / (2 * (1 + mat["nu"]))
        s = model["sections"][m["sec"]]
        R, L = local_axes(model, mid)
        truss = m.get("type", "frame") == "truss"
        k = k_local(E, G, s, L, truss)
        ql = R @ udl.get(mid, np.zeros(3))
        f = f_local_udl(ql, L, truss)
        k, f = condense(k, f, m.get("rel", ()))
        T = np.kron(np.eye(4), R)
        kg = T.T @ k @ T
        fg = T.T @ f
        dofs = np.r_[6 * pos[m["i"]]:6 * pos[m["i"]] + 6, 6 * pos[m["j"]]:6 * pos[m["j"]] + 6]
        r_, c_ = np.meshgrid(dofs, dofs, indexing="ij")
        rows.append(r_.ravel()); cols.append(c_.ravel()); vals.append(kg.ravel())
        F[dofs] += fg
        member_data[mid] = (k, f, T, dofs)
    for n, kk in model["springs"].items():
        for d in range(6):
            if kk[d]:
                rows.append(np.array([6 * pos[n] + d])); cols.append(np.array([6 * pos[n] + d])); vals.append(np.array([kk[d]]))
    K = sp.coo_matrix((np.concatenate(vals), (np.concatenate(rows), np.concatenate(cols))), shape=(ndof, ndof)).tocsr()
    for n, load in model["nodal"]:
        F[6 * pos[n]:6 * pos[n] + 6] += load
    fixed = np.zeros(ndof, bool)
    for n, r in model["supports"].items():
        for d in range(6):
            if r[d]:
                fixed[6 * pos[n] + d] = True
    for n in truss_only_nodes(model):
        fixed[6 * pos[n] + 3:6 * pos[n] + 6] = True
    free = ~fixed
    U = np.zeros(ndof)
    U[free] = spla.spsolve(K[free][:, free].tocsc(), F[free])
    Rfull = K @ U - F
    disp = {n: U[6 * pos[n]:6 * pos[n] + 6] for n in nodes}
    reac = {n: Rfull[6 * pos[n]:6 * pos[n] + 6] for n in model["supports"]}
    forces = {}
    for mid, (k, f, T, dofs) in member_data.items():
        forces[mid] = k @ (T @ U[dofs]) - f   # local end forces acting on the member
    return {"disp": disp, "reac": reac, "forces": forces}


def equivalent_nodal(model, mid, q):
    """Consistent end forces and moments (global, 12 values) for a global UDL q on member mid,
    with the member's end releases condensed out (a released end carries no fixed-end moment)."""
    m = model["members"][mid]
    mat = model["materials"][m["mat"]]
    E = mat["E"]; G = E / (2 * (1 + mat["nu"]))
    R, L = local_axes(model, mid)
    truss = m.get("type", "frame") == "truss"
    k = k_local(E, G, model["sections"][m["sec"]], L, truss)
    f = f_local_udl(R @ np.asarray(q, float), L, truss)
    _, f = condense(k, f, m.get("rel", ()))
    return np.kron(np.eye(4), R).T @ f
