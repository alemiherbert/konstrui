"""Kratos Multiphysics (StructuralMechanicsApplication) adapter, driven from Python."""
import os, sys, time, io, contextlib
import numpy as np

with contextlib.redirect_stdout(io.StringIO()):
    import KratosMultiphysics as KM
    import KratosMultiphysics.StructuralMechanicsApplication as SMA
    import KratosMultiphysics.LinearSolversApplication as LSA
KM.Logger.GetDefaultOutput().SetSeverity(KM.Logger.Severity.WARNING)
from model import local_axes, truss_only_nodes

BEAM_LINEAR = "CrLinearBeamElement3D2N"
BEAM_NONLINEAR = "CrBeamElement3D2N"
SHELL = os.environ.get("KRATOS_SHELL", "ShellThinElementCorotational3D4N")


def _vec(v):
    a = KM.Array3()
    a[0], a[1], a[2] = float(v[0]), float(v[1]), float(v[2])
    return a


def build(model, beam=BEAM_LINEAR, shell=None, udl_mode="line", km=None, mp=None):
    shell = shell or SHELL
    if km is None:
        km = KM.Model()
        mp = km.CreateModelPart("S")
    for v in (KM.DISPLACEMENT, KM.ROTATION, KM.REACTION, KM.REACTION_MOMENT, SMA.POINT_LOAD, SMA.POINT_MOMENT,
              KM.VELOCITY, KM.ACCELERATION, KM.ANGULAR_VELOCITY, KM.ANGULAR_ACCELERATION):
        mp.AddNodalSolutionStepVariable(v)
    mp.ProcessInfo[KM.DOMAIN_SIZE] = 3
    for n, p in model["nodes"].items():
        mp.CreateNewNode(n, *[float(c) for c in p])
    pid = 0
    props = {}
    def prop_for(kind, mat, sec=None, t=None):
        nonlocal pid
        key = (kind, mat, sec, t)
        if key in props:
            return props[key]
        pid += 1
        pr = mp.GetProperties()[pid]
        m = model["materials"][mat]
        pr.SetValue(KM.YOUNG_MODULUS, m["E"])
        pr.SetValue(KM.POISSON_RATIO, m["nu"])
        pr.SetValue(KM.DENSITY, m.get("rho", 0.0))
        if kind == "beam" or kind == "truss":
            s = model["sections"][sec]
            pr.SetValue(SMA.CROSS_AREA, s["A"])
            if kind == "beam":
                pr.SetValue(SMA.I22, s["Iy"])
                pr.SetValue(SMA.I33, s["Iz"])
                pr.SetValue(SMA.TORSIONAL_INERTIA, s["J"])
                if s.get("Avy"):
                    pr.SetValue(SMA.AREA_EFFECTIVE_Y, s["Avy"])
                if s.get("Avz"):
                    pr.SetValue(SMA.AREA_EFFECTIVE_Z, s["Avz"])
                pr.SetValue(KM.CONSTITUTIVE_LAW, SMA.BeamConstitutiveLaw())
            else:
                pr.SetValue(KM.CONSTITUTIVE_LAW, SMA.TrussConstitutiveLaw())
        elif kind == "shell":
            pr.SetValue(KM.THICKNESS, t)
            pr.SetValue(KM.CONSTITUTIVE_LAW, SMA.LinearElasticPlaneStress2DLaw() if hasattr(SMA, "LinearElasticPlaneStress2DLaw") else KM.LinearElasticPlaneStress2DLaw())
        elif kind == "plain":
            pass
        props[key] = pr
        return pr
    eid = 0
    for mid, m in model["members"].items():
        eid += 1
        if m.get("type", "frame") == "truss":
            el = mp.CreateNewElement("TrussLinearElement3D2N" if beam == BEAM_LINEAR else "TrussElement3D2N", mid, [m["i"], m["j"]], prop_for("truss", m["mat"], m["sec"]))
        else:
            el = mp.CreateNewElement(beam, mid, [m["i"], m["j"]], prop_for("beam", m["mat"], m["sec"]))
            R, L = local_axes(model, mid)
            el.SetValue(KM.LOCAL_AXIS_2, _vec(R[1]))
            rel = m.get("rel", ())
            if rel:
                # local dof order per node: ux uy uz rx ry rz; element dofs 0..11
                idx = {"myi": 4, "mzi": 5, "myj": 10, "mzj": 11}
                lst = sorted(idx[r] for r in rel)
                el.SetValue(SMA.CONDENSED_DOF_LIST, lst)
    off = 100000
    for qid, q in model["quads"].items():
        mp.CreateNewElement(shell, off + qid, q["nodes"], prop_for("shell", q["mat"], t=q["t"]))
    # springs and lumped masses: one nodal element per node
    plain = mp.GetProperties()[999]
    nid_el = 200000
    for n in set(model["springs"]) | set(model["masses"]):
        nid_el += 1
        el = mp.CreateNewElement("NodalConcentratedElement3D1N", nid_el, [n], plain)
        kk = model["springs"].get(n, [0] * 6)
        el.SetValue(SMA.NODAL_DISPLACEMENT_STIFFNESS, _vec(kk[:3]))
        el.SetValue(SMA.NODAL_ROTATIONAL_STIFFNESS, _vec(kk[3:]))
        el.SetValue(KM.NODAL_MASS, float(model["masses"].get(n, 0.0)))
    has_rot = True
    for var, r in [(KM.DISPLACEMENT_X, KM.REACTION_X), (KM.DISPLACEMENT_Y, KM.REACTION_Y), (KM.DISPLACEMENT_Z, KM.REACTION_Z),
                   (KM.ROTATION_X, KM.REACTION_MOMENT_X), (KM.ROTATION_Y, KM.REACTION_MOMENT_Y), (KM.ROTATION_Z, KM.REACTION_MOMENT_Z)]:
        KM.VariableUtils().AddDof(var, r, mp)
    restrained = {n: list(rr) for n, rr in model["supports"].items()}
    for n in truss_only_nodes(model):
        rr = restrained.setdefault(n, [False] * 6)
        rr[3] = rr[4] = rr[5] = True
    dofvars = [KM.DISPLACEMENT_X, KM.DISPLACEMENT_Y, KM.DISPLACEMENT_Z, KM.ROTATION_X, KM.ROTATION_Y, KM.ROTATION_Z]
    for n, rr in restrained.items():
        nd = mp.GetNode(n)
        for d in range(6):
            if rr[d]:
                nd.Fix(dofvars[d])
    cid = 0
    nodal = [(n, np.array(f, float)) for n, f in model["nodal"]]
    if udl_mode == "consistent":
        from reference import equivalent_nodal
        for mid, q in model["udl"]:
            m = model["members"][mid]
            fg = equivalent_nodal(model, mid, q)
            nodal.append((m["i"], fg[:6])); nodal.append((m["j"], fg[6:]))
    tot = {}
    for n, f in nodal:
        tot[n] = tot.get(n, np.zeros(6)) + np.asarray(f, float)
    for n, f in tot.items():   # one condition per node: each condition applies the node's whole POINT_LOAD
        nd = mp.GetNode(n)
        cid += 1
        mp.CreateNewCondition("PointLoadCondition3D1N", cid, [n], plain)
        nd.SetSolutionStepValue(SMA.POINT_LOAD, _vec(f[:3]))
        if np.any(f[3:] != 0):
            cid += 1
            mp.CreateNewCondition("PointMomentCondition3D1N", cid, [n], plain)
            nd.SetSolutionStepValue(SMA.POINT_MOMENT, _vec(f[3:]))
    for mid, q in (model["udl"] if udl_mode == "line" else []):
        cid += 1
        m = model["members"][mid]
        c = mp.CreateNewCondition("LineLoadCondition3D2N", cid, [m["i"], m["j"]], plain)
        c.SetValue(SMA.LINE_LOAD, _vec(q))
        R, L = local_axes(model, mid)
        c.SetValue(KM.LOCAL_AXIS_2, _vec(R[1]))
    for qid, p in model["pressure"]:
        cid += 1
        q = model["quads"][qid]
        c = mp.CreateNewCondition("SurfaceLoadCondition3D4N", cid, q["nodes"], plain)
        c.SetValue(SMA.SURFACE_LOAD, _vec([0, 0, -p]))
    return km, mp


def _solver():
    return LSA.SparseLUSolver()


def _results(mp, model):
    disp, reac = {}, {}
    for n in model["nodes"]:
        nd = mp.GetNode(n)
        disp[n] = np.r_[np.array(nd.GetSolutionStepValue(KM.DISPLACEMENT)), np.array(nd.GetSolutionStepValue(KM.ROTATION))]
        if n in model["supports"]:
            reac[n] = np.r_[np.array(nd.GetSolutionStepValue(KM.REACTION)), np.array(nd.GetSolutionStepValue(KM.REACTION_MOMENT))]
    return {"disp": disp, "reac": reac}


def linear(model, shell=None, udl_mode="line"):
    t = time.perf_counter()
    km, mp = build(model, shell=shell, udl_mode=udl_mode)
    scheme = KM.ResidualBasedIncrementalUpdateStaticScheme()
    bs = KM.ResidualBasedBlockBuilderAndSolver(_solver())
    st = KM.ResidualBasedLinearStrategy(mp, scheme, bs, True, False, False, False)
    st.SetEchoLevel(0)
    st.Initialize(); st.InitializeSolutionStep(); st.Predict(); st.SolveSolutionStep(); st.FinalizeSolutionStep()
    out = _results(mp, model)
    out["time"] = time.perf_counter() - t
    return out


def nonlinear(model, n_steps=10, tol=1e-10, max_it=50):
    """Geometrically nonlinear (corotational) static analysis, load applied in n_steps."""
    km, mp = build(model, beam=BEAM_NONLINEAR)
    loads = {}
    for nd in mp.Nodes:
        loads[nd.Id] = (np.array(nd.GetSolutionStepValue(SMA.POINT_LOAD)), np.array(nd.GetSolutionStepValue(SMA.POINT_MOMENT)))
    scheme = KM.ResidualBasedIncrementalUpdateStaticScheme()
    bs = KM.ResidualBasedBlockBuilderAndSolver(_solver())
    conv = KM.DisplacementCriteria(tol, 1e-14)
    st = KM.ResidualBasedNewtonRaphsonStrategy(mp, scheme, conv, bs, max_it, True, False, True)
    st.SetEchoLevel(0)
    st.Initialize()
    for step in range(1, n_steps + 1):
        mp.CloneTimeStep(float(step))
        lam = step / n_steps
        for nd in mp.Nodes:
            F, M = loads[nd.Id]
            nd.SetSolutionStepValue(SMA.POINT_LOAD, _vec(F * lam))
            nd.SetSolutionStepValue(SMA.POINT_MOMENT, _vec(M * lam))
        st.InitializeSolutionStep(); st.Predict(); ok = st.SolveSolutionStep(); st.FinalizeSolutionStep()
    return _results(mp, model)


def modal(model, n=6, lumped=False):
    km, mp = build(model)
    # Spectra needs a Krylov space well inside the system size, or it crashes; cap the request on tiny models
    n = min(n, max(1, (6 * len(model["nodes"])) // 3 - 1))
    mp.ProcessInfo[KM.COMPUTE_LUMPED_MASS_MATRIX] = lumped
    settings = KM.Parameters("""{"solver_type":"spectra_sym_g_eigs_shift","number_of_eigenvalues":%d,"max_iteration":1000,"echo_level":0}""" % n)
    eig = LSA.SpectraSymGEigsShiftSolver(settings)
    bs = KM.ResidualBasedBlockBuilderAndSolver(eig)
    scheme = SMA.EigensolverDynamicScheme()
    st = SMA.EigensolverStrategy(mp, scheme, bs, 1.0, 1e10)  # mass/stiffness diagonal for fixed dofs
    st.SetEchoLevel(0)
    st.Initialize(); st.InitializeSolutionStep(); st.Predict(); st.SolveSolutionStep(); st.FinalizeSolutionStep()
    ev = list(mp.ProcessInfo[SMA.EIGENVALUE_VECTOR])
    return sorted(np.sqrt(np.abs(ev)) / (2 * np.pi))[:n]


def _tangent(mp, scheme, bs):
    import scipy.sparse as sp
    A = KM.CompressedMatrix(); b = KM.Vector(); x = KM.Vector()
    bs.SetUpDofSet(scheme, mp); bs.SetUpSystem(mp)
    bs.ResizeAndInitializeVectors(scheme, A, x, b, mp)
    bs.BuildLHS(scheme, mp, A)
    from KratosMultiphysics.scipy_conversion_tools import to_csr
    K = to_csr(A)
    free = np.array([not d.IsFixed() for d in bs.GetDofSet()])
    eq = np.array([d.EquationId for d in bs.GetDofSet()])
    idx = eq[free]
    return K[idx][:, idx].toarray()


def buckling(model, n=3, eps=1e-3):
    """Linear buckling from Kratos' own corotational beam tangent: K(0) and K(eps*load) give
    the geometric stiffness Kg = (K(eps) - K(0)) / eps; then solve K(0) v = -lambda Kg v.
    (Kratos 10.4's prebuckling analysis stage crashed here, so this repeats its idea directly.)"""
    import scipy.linalg as sl
    km, mp = build(model, beam=BEAM_NONLINEAR)
    loads = {nd.Id: (np.array(nd.GetSolutionStepValue(SMA.POINT_LOAD)), np.array(nd.GetSolutionStepValue(SMA.POINT_MOMENT))) for nd in mp.Nodes}
    scheme = KM.ResidualBasedIncrementalUpdateStaticScheme()
    bs = KM.ResidualBasedBlockBuilderAndSolver(_solver())
    conv = KM.DisplacementCriteria(1e-12, 1e-16)
    st = KM.ResidualBasedNewtonRaphsonStrategy(mp, scheme, conv, bs, 50, True, False, True)
    st.SetEchoLevel(0)
    st.Initialize()
    mp.CloneTimeStep(1.0)
    st.InitializeSolutionStep()
    K0 = _tangent(mp, scheme, bs)
    for nd in mp.Nodes:
        F, M = loads[nd.Id]
        nd.SetSolutionStepValue(SMA.POINT_LOAD, _vec(F * eps)); nd.SetSolutionStepValue(SMA.POINT_MOMENT, _vec(M * eps))
    st.Predict(); st.SolveSolutionStep()
    K1 = _tangent(mp, scheme, bs)
    Kg = (K1 - K0) / eps
    w = sl.eigvals(K0, -Kg)
    w = np.real(w[np.isfinite(w) & (np.abs(np.imag(w)) < 1e-6 * np.abs(w)) & (np.real(w) > 0)])
    return sorted(w)[:n]
