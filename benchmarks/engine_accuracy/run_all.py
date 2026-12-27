"""Runs every benchmark through PyNite, Kratos, Stabileo and OpenSees and writes results.json.

    python run_all.py [--quick]

Relative error = (engine - exact) / |exact|.
"""
import json, math, sys, time, traceback
import numpy as np
import cases, buildings, reference
import eng_pynite as PN, eng_stabileo as ST
import eng_kratos as _KR
import eng_opensees as _OS
import multiprocessing as _mp


class _Isolated:
    """Kratos keeps global state between models and, after many models in one process, can corrupt
    its heap and kill the whole run. Each Kratos call therefore runs in its own forked process."""

    def __init__(self, mod):
        self._mod = mod

    def __getattr__(self, name):
        fn = getattr(self._mod, name)
        if not callable(fn):
            return fn

        def call(*a, **k):
            ctx = _mp.get_context("fork")
            recv, send = ctx.Pipe(duplex=False)

            def child():
                try:
                    send.send(("ok", fn(*a, **k)))
                except Exception as e:
                    send.send(("err", f"{type(e).__name__}: {e}"))

            p = ctx.Process(target=child)
            p.start(); send.close()
            try:
                out = recv.recv() if recv.poll(1800) else ("err", "timed out")
            except EOFError:
                out = None
            p.join(5)
            if out is None:
                raise RuntimeError(f"Kratos process crashed (exit code {p.exitcode})")
            if out[0] == "err":
                raise RuntimeError(out[1])
            return out[1]
        return call


KR = _Isolated(_KR)
# OpenSees also keeps one global model per process; isolate it the same way so a crash costs one row
OS = _Isolated(_OS)

QUICK = "--quick" in sys.argv
OUT = []


def rel(v, exact):
    if v is None or exact is None or (isinstance(v, float) and math.isnan(v)):
        return None
    return (float(v) - exact) / abs(exact)


def attempt(fn, *a, **k):
    try:
        t = time.perf_counter()
        r = fn(*a, **k)
        return r, None, time.perf_counter() - t
    except Exception as e:
        return None, f"{type(e).__name__}: {str(e)[:300]}", None


def record(group, case, check, exact, values, note=""):
    row = {"group": group, "case": case, "check": check, "exact": exact, "note": note, "engines": {}}
    for en, (v, err) in values.items():
        row["engines"][en] = {"value": None if v is None else float(v), "rel": rel(v, exact), "error": err}
    OUT.append(row)
    cells = "  ".join(f"{en}={'ERR' if d['error'] else ('%.3e' % d['rel'] if d['rel'] is not None else d['value'])}" for en, d in row["engines"].items())
    print(f"[{group}] {case} | {check}: {cells}", flush=True)


def run_static(group, name, model, checks, engines):
    res = {en: attempt(fn, model) for en, fn in engines.items()}
    for label, get, exact in checks:
        if exact is None:
            continue
        vals = {}
        for en, (r, err, _) in res.items():
            if err:
                vals[en] = (None, err)
            else:
                try:
                    v = get(r)
                    vals[en] = (None if (isinstance(v, float) and math.isnan(v)) else v, None)
                except Exception as e:
                    vals[en] = (None, str(e))
        record(group, name, label, exact, vals)
    return res


def field_error(r, ref, part="disp"):
    """max |engine - reference| over all nodes and translations, divided by max |reference|."""
    keys = ref[part].keys()
    if part == "disp":
        a = np.array([r[part][k][:3] for k in keys]); b = np.array([ref[part][k][:3] for k in keys])
    else:
        a = np.array([r[part][k] for k in keys]); b = np.array([ref[part][k] for k in keys])
    return float(np.max(np.abs(a - b)) / np.max(np.abs(b)))


LIN = {"PyNite": PN.linear, "Kratos": KR.linear, "Stabileo": ST.linear, "OpenSees": OS.linear}
LIN_REF = dict(LIN, **{"Kratos (+end moments)": lambda m: KR.linear(m, udl_mode="consistent"), "numpy reference": reference.solve})

# ---------------------------------------------------------------- 1. closed-form beams and frames
G1 = "1 Beams and frames (closed form)"
for name, (m, ch) in [
    ("Cantilever, tip load, 1 element", cases.cantilever(1)),
    ("Simply supported, UDL, 2 elements", cases.ss_udl(2)),
    ("Simply supported, UDL, 8 elements", cases.ss_udl(8)),
    ("Fixed-fixed, UDL, 4 elements", cases.fixed_udl(4)),
    ("Propped cantilever, UDL", cases.propped_udl(4)),
    ("Cantilever in torsion", cases.torsion()),
    ("Deep cantilever, shear deformation", cases.timoshenko()),
    ("Beam on a spring support", cases.spring_beam()),
    ("Two spans with internal hinge (Gerber)", cases.gerber()),
    ("Pin-jointed truss bridge", cases.truss_bridge()),
    ("L-shaped cantilever (bending + torsion)", cases.space_frame_L()),
    ("Sloping rafter, vertical UDL", cases.inclined_rafter()),
]:
    res = run_static(G1, name, m, ch, LIN_REF)
    ref = res["numpy reference"][0]
    for en in ("PyNite", "Kratos", "Kratos (+end moments)", "Stabileo", "OpenSees"):
        r, err, _ = res[en]
        record(G1, name, "all displacements vs numpy reference", 0.0 if False else None,
               {en: (None if err else field_error(r, ref), err)}, note="field") if False else None
        if not err:
            OUT.append({"group": G1, "case": name, "check": "field error vs numpy reference", "engine": en,
                        "disp": field_error(r, ref), "reac": field_error(r, ref, "reac")})

# ---------------------------------------------------------------- 2. second order
G2 = "2 Second-order (P-delta) column"
for ratio in ([0.3] if QUICK else [0.1, 0.3, 0.6, 0.9]):
    for n in ([4] if QUICK else [1, 2, 4, 10]):
        m, ch = cases.pdelta_column(ratio, n)
        label, get, exact = ch[0]
        vals = {}
        for en, fn in [("PyNite", PN.pdelta), ("Kratos (corotational)", KR.nonlinear), ("Stabileo", ST.pdelta), ("Stabileo (corotational)", ST.corotational),
                       ("OpenSees (P-delta transf)", OS.pdelta), ("OpenSees (corotational)", OS.corotational)]:
            r, err, _ = attempt(fn, m)
            vals[en] = (None if err else get(r), err)
        lin = reference.solve(m)
        vals["first-order (no P-delta)"] = (get(lin), None)
        record(G2, f"Cantilever column, P = {ratio:.1f} Pcr, {n} element(s)", label, exact, vals)

G2b = "2b Second-order portal frame"
fine, _ = cases.pdelta_portal(n_el=20)
# exact converged sway: 20 elements per member, consensus of the engines that support it
def sway_node(m):
    return [k for k, p in m["nodes"].items() if np.allclose(p, (0, 0, 4.0))][0]
conv = {}
for en, fn in [("Stabileo", ST.pdelta), ("Kratos (corotational)", KR.nonlinear), ("PyNite", PN.pdelta)]:
    r, err, _ = attempt(fn, fine)
    conv[en] = None if err else r["disp"][sway_node(fine)][0]
print("portal converged sway (20 el/member):", conv)
good = [v for v in conv.values() if v is not None]
exact_portal = float(np.median(good)) if good else None
for n in ([1] if QUICK else [1, 2, 4]):
    m, _ = cases.pdelta_portal(n_el=n)
    vals = {}
    for en, fn in [("PyNite", PN.pdelta), ("Kratos (corotational)", KR.nonlinear), ("Stabileo", ST.pdelta),
                   ("OpenSees (P-delta transf)", OS.pdelta), ("OpenSees (corotational)", OS.corotational),
                   ("OpenSees ElasticTimoshenkoBeam + P-delta (ignored)", lambda mm: OS.pdelta(mm, timo="elastic"))]:
        r, err, _ = attempt(fn, m)
        vals[en] = (None if err else r["disp"][sway_node(m)][0], err)
    vals["first-order (no P-delta)"] = (reference.solve(m)["disp"][sway_node(m)][0], None)
    record(G2b, f"Fixed-base portal, P = 1500 kN per column, {n} element(s) per member", "sway (vs 20-element converged)", exact_portal, vals,
           note=json.dumps({k: v for k, v in conv.items()}))

# same portal with shear deformation switched off (no shear areas): isolates PyNite's missing shear term
def no_shear(m):
    for sec in m["sections"].values():
        sec.pop("Avy", None); sec.pop("Avz", None)
    return m
fine_ns = no_shear(cases.pdelta_portal(n_el=20)[0])
conv_ns = {}
for en, fn in [("Stabileo", ST.pdelta), ("Kratos (corotational)", KR.nonlinear), ("PyNite", PN.pdelta)]:
    r, err, _ = attempt(fn, fine_ns)
    conv_ns[en] = None if err else r["disp"][sway_node(fine_ns)][0]
print("portal converged sway, no shear areas:", conv_ns)
good = [v for v in conv_ns.values() if v is not None]
exact_ns = float(np.median(good)) if good else None
for n in ([1] if QUICK else [1, 4]):
    m = no_shear(cases.pdelta_portal(n_el=n)[0])
    vals = {}
    for en, fn in [("PyNite", PN.pdelta), ("Kratos (corotational)", KR.nonlinear), ("Stabileo", ST.pdelta),
                   ("OpenSees (P-delta transf)", OS.pdelta), ("OpenSees (corotational)", OS.corotational)]:
        r, err, _ = attempt(fn, m)
        vals[en] = (None if err else r["disp"][sway_node(m)][0], err)
    record(G2b, f"Same portal without shear deformation, {n} element(s) per member", "sway (vs 20-element converged)", exact_ns, vals,
           note=json.dumps(conv_ns))

# ---------------------------------------------------------------- 3. buckling
G3 = "3 Elastic critical load (buckling)"
for kind in ("pinned", "cantilever", "fixed"):
    for n in ([4] if QUICK else [1, 2, 4, 8]):
        m, ch = cases.euler(kind, n)
        label, get, exact = ch[0]
        vals = {"PyNite": (None, "no linear buckling analysis in PyNite")}
        for en, fn in [("Kratos", KR.buckling), ("Stabileo", ST.buckling), ("OpenSees", OS.buckling)]:
            r, err, _ = attempt(fn, m)
            try:
                vals[en] = (None if err else get(r), err)
            except Exception as e:
                vals[en] = (None, f"no mode returned ({e})")
        record(G3, f"Euler column, {kind}, {n} element(s)", label, exact, vals)

# ---------------------------------------------------------------- 4. modal
G4 = "4 Natural frequencies"
for name, (m, ch) in [("Cantilever, 2 elements", cases.modal_cantilever(2)), ("Cantilever, 10 elements", cases.modal_cantilever(10)),
                      ("Simply supported beam, 10 elements", cases.modal_ss(10)), ("3-storey shear building, lumped masses", cases.shear_building())]:
    res = {}
    res["PyNite"] = attempt(lambda mm: PN.modal(mm, 8)[0], m)
    res["Kratos (consistent mass)"] = attempt(lambda mm: KR.modal(mm, 8), m)
    if "2 elements" in name:
        # with only 2 elements the lumped matrix has zero rotary mass on almost every free dof and the
        # shift-invert eigensolver returns repeated spurious roots; not a meaningful comparison
        res["Kratos (lumped mass)"] = (None, "spurious repeated roots with 2 elements (zero rotary mass)", 0)
    else:
        res["Kratos (lumped mass)"] = attempt(lambda mm: KR.modal(mm, 8, lumped=True), m)
    res["Stabileo"] = attempt(lambda mm: ST.modal(mm, 8)[0], m)
    res["OpenSees"] = attempt(lambda mm: OS.modal(mm, 8), m)
    for label, get, exact in ch:
        vals = {}
        for en, (r, err, _) in res.items():
            try:
                vals[en] = (None if err else get(r), err)
            except Exception as e:
                vals[en] = (None, str(e))
        record(G4, name, label, exact, vals)

# ---------------------------------------------------------------- 5. plates and shells
G5 = "5 Plates and shells"
SHELLS = {"PyNite": PN.linear, "Kratos thin shell": lambda m: KR.linear(m, shell="ShellThinElementCorotational3D4N"),
          "Stabileo": ST.linear,
          "OpenSees ShellMITC4": lambda m: OS.linear(m, shell="ShellMITC4"),
          "OpenSees ShellDKGQ": lambda m: OS.linear(m, shell="ShellDKGQ")}
# Kratos' thick quad shell (ShellThickElementCorotational3D4N) is left out: in this pip build it gives a
# singular matrix, garbage deflections or a heap crash on every plate tried.
for N in ([8] if QUICK else [4, 8, 16, 32]):
    run_static(G5, f"Simply supported square plate, {N}x{N} mesh", *cases.square_plate(N), SHELLS)
    run_static(G5, f"Clamped square plate, {N}x{N} mesh", *cases.square_plate(N, edge="clamped"), SHELLS)
    run_static(G5, f"Scordelis-Lo roof, {N}x{N} mesh", *cases.scordelis_lo(N), SHELLS)

# ---------------------------------------------------------------- 6. buildings
G6 = "6 Buildings (vs independent reference)"
for name, kw in buildings.BUILDINGS.items():
    if QUICK and "large" in name:
        continue
    m = buildings.grid_building(**kw)
    t = time.perf_counter(); ref = reference.solve(m); tref = time.perf_counter() - t
    row = {"group": G6, "case": name, "nodes": len(m["nodes"]), "members": len(m["members"]), "engines": {}}
    for en, fn in [("PyNite", PN.linear), ("Kratos", KR.linear), ("Kratos (+end moments)", lambda mm: KR.linear(mm, udl_mode="consistent")), ("Stabileo", ST.linear), ("OpenSees", OS.linear)]:
        r, err, dt = attempt(fn, m)
        if err:
            row["engines"][en] = {"error": err}
        else:
            row["engines"][en] = {"disp": field_error(r, ref), "reac": field_error(r, ref, "reac"), "seconds": dt,
                                  "roof_drift": float(max(abs(v[0]) for v in r["disp"].values()))}
    row["engines"]["numpy reference"] = {"seconds": tref, "roof_drift": float(max(abs(v[0]) for v in ref["disp"].values()))}
    OUT.append(row)
    print(f"[{G6}] {name} ({len(m['nodes'])} nodes): " + "  ".join(f"{k}: {v.get('disp', v.get('error','')) if 'disp' in v or 'error' in v else ''}" for k, v in row["engines"].items()), flush=True)

# second-order and modal on B2: engine against engine
G7 = "7 Buildings, second order and modal (engine vs engine)"
m = buildings.grid_building(**buildings.BUILDINGS["B2 10-storey 5x4 bays"])
mc = dict(m); mc["udl"] = []
# turn UDLs into nodal loads so every engine sees the same load (Kratos line-load issue removed)
import copy
mc = copy.deepcopy(m)
from reference import equivalent_nodal
for mid, q in m["udl"]:
    fg = equivalent_nodal(m, mid, q)
    mc["nodal"].append((m["members"][mid]["i"], list(fg[:6]))); mc["nodal"].append((m["members"][mid]["j"], list(fg[6:])))
mc["udl"] = []
lin = reference.solve(mc)
pd = {}
for en, fn in [("PyNite", PN.pdelta), ("Kratos (corotational)", lambda mm: KR.nonlinear(mm, n_steps=5)), ("Stabileo", ST.pdelta), ("Stabileo (corotational)", lambda mm: ST.corotational(mm, n_inc=5)),
                   ("OpenSees (P-delta transf)", OS.pdelta), ("OpenSees (corotational)", lambda mm: OS.corotational(mm, n_steps=5))]:
    r, err, dt = attempt(fn, mc)
    pd[en] = {"error": err} if err else {"roof_drift_x": float(max(v[0] for v in r["disp"].values())), "seconds": dt}
pd["first-order"] = {"roof_drift_x": float(max(v[0] for v in lin["disp"].values()))}
OUT.append({"group": G7, "case": "B2 10-storey, P-delta roof drift (x)", "engines": pd})
print(G7, pd, flush=True)
mm = copy.deepcopy(mc)
for n, p in mm["nodes"].items():
    if p[2] > 0:
        mm["masses"][n] = 20.0
md = {}
md["PyNite"] = attempt(lambda x: PN.modal(x, 6)[0], mm)
md["Kratos (consistent mass)"] = attempt(lambda x: KR.modal(x, 6), mm)
md["Kratos (lumped mass)"] = attempt(lambda x: KR.modal(x, 6, lumped=True), mm)
md["Stabileo"] = attempt(lambda x: ST.modal(x, 6)[0], mm)
md["OpenSees"] = attempt(lambda x: OS.modal(x, 6), mm)
OUT.append({"group": G7, "case": "B2 10-storey, first 6 frequencies (Hz), 20 t per floor node + member mass",
            "engines": {k: ({"error": e} if e else {"freqs": [float(f) for f in r], "seconds": dt}) for k, (r, e, dt) in md.items()}})
print(G7, {k: (e or [round(f, 4) for f in r]) for k, (r, e, dt) in md.items()}, flush=True)

# slab + frame
for nmesh in ([4] if QUICK else [4, 8, 16]):
    m, cn = buildings.slab_frame(nmesh)
    sv = {}
    for en, fn in SHELLS.items():
        r, err, dt = attempt(fn, m)
        sv[en] = {"error": err} if err else {"slab_centre_deflection": float(r["disp"][cn][2]), "seconds": dt}
    OUT.append({"group": G7, "case": f"Slab on beams and columns, 2x2 bays, {nmesh}x{nmesh} quads per bay", "engines": sv})
    print(G7, "slab", nmesh, sv, flush=True)

json.dump(OUT, open("results.json", "w"), indent=1, default=float)
ST.engine().close()
print("done")
