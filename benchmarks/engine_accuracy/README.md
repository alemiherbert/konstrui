# Engine accuracy benchmarks: PyNite vs Kratos vs Stabileo vs OpenSees

This harness runs the same structural models through four finite element engines and scores each
result against an exact answer where one exists, or against the other engines where it does not.
It is a test bench only; it does not change any engine.

| Engine | Version | How it is driven |
|---|---|---|
| Stabileo | the `konstrui-engine` program in this repo (`cargo build --release -p konstrui-engine-host`) | JSON frames over stdin/stdout (`host/PROTOCOL.md`) |
| PyNite | PyNiteFEA 3.4.0 | Python API |
| Kratos | KratosMultiphysics 10.4.4 + StructuralMechanics + LinearSolvers | Python API, model part built by hand |
| OpenSees | OpenSeesPy 3.8.0 | Python API |
| referee | `reference.py`, a small numpy direct-stiffness 3D frame solver (Timoshenko, releases, springs, UDL) | used to score buildings that have no closed form |

## Running

```bash
python -m venv venv && . venv/bin/activate
pip install PyNiteFEA==3.4.0 KratosMultiphysics==10.4.4 KratosStructuralMechanicsApplication==10.4.4 \
            KratosLinearSolversApplication==10.4.4 openseespy==3.8.0 numpy scipy
cargo build --release -p konstrui-engine-host     # from the repo root
cd benchmarks/engine_accuracy
python run_all.py            # full run, writes results.json (about 4 minutes on 4 cores)
python run_all.py --quick    # one mesh per case
```

Each Kratos and OpenSees call runs in its own forked process, because Kratos can corrupt its heap after
many models in one process and take the whole run down, and OpenSees keeps one global model per process.

## Files

| File | What it holds |
|---|---|
| `model.py` | neutral model format (nodes, members, sections, supports, springs, loads, quads, masses) and local-axis rule |
| `eng_stabileo.py`, `eng_pynite.py`, `eng_kratos.py`, `eng_opensees.py` | one adapter per engine: neutral model in, displacements, reactions and frequencies out |
| `reference.py` | numpy referee solver |
| `cases.py` | closed-form and published benchmark cases |
| `buildings.py` | parametric building generator (B1 to B6) and a slab-on-frame model |
| `run_all.py` | runs everything and writes `results.json` |
| `summarize.py` | prints `results.json` as plain tables |

## Cases

1. Closed-form frames: cantilever, simply supported, fixed and propped beams under UDL, torsion,
   deep (Timoshenko) cantilever, beam on springs, Gerber beam with a hinge, Warren truss, 3D L frame,
   inclined rafter. Several mesh densities.
2. Second order: cantilever column against the exact beam-column formula at 0.1 to 0.9 Pcr, and a
   fixed-base portal frame (with and without shear deformation).
3. Elastic critical load: Euler columns (pinned, cantilever, fixed) at 1 to 8 elements.
4. Natural frequencies: Euler-Bernoulli cantilever and simply supported beam, 3-storey shear building.
5. Plates and shells: Navier simply supported and clamped square plates, Scordelis-Lo roof (-0.3024 ft).
6. Buildings B1 to B6 (3 to 20 storeys, up to 10x10 bays, L-shape, set-back, sloped roof, X-bracing,
   pinned beams, shear deformation), scored node by node against the numpy referee.
7. B2 second order and modal (engine against engine), slab on beams and columns.

## Adapter notes that matter for the numbers

- PyNite uses global Y as vertical; the adapter maps (x, y, z) to (x, z, -y) and aligns member
  rotation numerically.
- PyNite members are Euler-Bernoulli only; shear areas are ignored.
- Kratos `LineLoadCondition3D2N` lumps a distributed load to the end nodes with no fixed-end moments;
  the "Kratos (+end moments)" rows apply the consistent end forces and moments as nodal loads instead.
- Kratos' consistent beam mass includes rotary inertia; Stabileo and PyNite do not.
- Kratos' prebuckling strategy crashes in this build, so Kratos buckling here is computed from its own
  corotational beam tangent: Kg = (K(eps·load) - K(0)) / eps, then K0 v = -lambda Kg v.
- PyNite has no linear buckling analysis.
- OpenSees: elasticBeamColumn (with `-releasey`/`-releasez`) for slender members, ElasticTimoshenkoBeam
  where shear areas are given, `truss`, zeroLength springs to a fixed ghost node, `eleLoad -beamUniform`
  for member loads (fixed-end moments included), ShellMITC4 and ShellDKGQ with an elastic
  membrane-plate section, pressure as tributary nodal loads.
- OpenSees' ElasticTimoshenkoBeam ignores the PDelta and Corotational transformations and returns the
  first-order answer with no warning. Second-order runs therefore use forceBeamColumn with an Elastic
  section plus Vy/Vz shear springs (section Aggregator); the "ElasticTimoshenkoBeam + P-delta (ignored)"
  row keeps the trap visible.
- OpenSees' PDelta transformation adds only the chord (P-Δ) term, so its P-delta and buckling results
  converge with mesh only. OpenSees has no linear buckling command; buckling uses the same tangent
  difference as Kratos, on the PDelta transformation.
- OpenSees modal: Arpack refuses models with few mass-carrying dofs; the adapter then uses the full
  LAPACK solver and drops the zero (massless) roots.
