# konstrui-engine against OpenSees

The same structures are given to `konstrui-engine` (over its own protocol) and to OpenSees, both are run, and the numbers compared.

## Run it again
1. Build the engine: `cargo build --release -p konstrui-engine-host`
2. Make a Python with OpenSees, outside the repo: `python3 -m venv ~/ops && ~/ops/bin/pip install openseespy numpy scipy`
3. `PY=~/ops/bin/python sh run_all.sh` (about eight minutes on four cores), or name the parts: `PY=~/ops/bin/python sh run_all.sh run_shells findings`

Text output goes to `results/`, raw numbers beside it as JSON (not kept in the repo). `KONSTRUI_ENGINE=/path/to/konstrui-engine` tests another
build. The results here are of 28 December 2026: engine 0.6.2 with the fixes below, built with Rust 1.100.1 (the repo pins 1.99.1,
which could not be downloaded), OpenSees 3.8.0 from openseespy 3.8.0.0. `results/before/` holds what the engine said before the fixes.

## What the comparison found, and what was mended
Numbers in brackets are those in `results/findings.txt`, which has the smallest model for each.

| | Before | Now |
|---|---|---|
| Truss bars with a load across them (8) | shear and bending given as zero, no warning; 35 of the 36 chosen structures agree with OpenSees | all 36 agree |
| Members rolled by 90°, 180° or 270° with a release; connectors beside a sloping released member (1, 2) | of 1,500 random 3D models 48 sound ones refused, one solved wrongly | 5 refused, four of them as too close to unstable to decide; none wrong |
| Joints that turn freely about a sloping axis (3): 166 such sound frames | P-Delta solved 111, buckling 94, vibration 129, large displacement 42 | 166, 166, 163 and 149; the answers agree with OpenSees and a separate matrix solution |
| Shells on a tight curve (4): strip of 3 m and of 1 m radius against solid elements | four-node 7 % and 41 % too flexible, nine-node 22 % and 104 %, worse with each finer mesh | within 1 %, nine-node within 3 % |

Flat plates, walls, roofs and cylinders moved by less than 1 %, and a wall one element deep not at all. The one larger change is the pinched
hemisphere on the coarsest nine-node mesh, 11 % down from a value that was already a quarter of the right one.

Left as they are:
- **A member or column free to spin between its two ends** is refused by every analysis (20 of the 186 sound frames in
  `results/run_free_joints.txt`). That is deliberate: the engine's own tests ask for it. Holding the twist at one end cures it.
- **Members left in one piece** (5): buckling and P-Delta miss the bending between a member's ends, with no warning. A pin-ended
  column comes out 22 % too strong. Cut compression members into four.
- **Large displacements with free joints:** 17 of the 166 frames still end without an answer, and say so.
- **Strongly twisted shells** are still withheld by the engine, though their error is now below 2 % (see
  `engine/tests/benchmarks/KNOWN_ISSUES.md`).
- **The second-order ratio in a linear result** is not always the same for the same model, 1.41 on one call and 0 on the next in
  one case. The host test `parity` fails now and then for that reason, before these changes too.

## What is what
| File | What it does |
|---|---|
| `kengine.py` | talks to the engine program |
| `opsmodel.py`, `shells.py` | build the same model in OpenSees: members, releases, springs, connectors, ties, temperature, shells |
| `compare.py`, `isolate.py`, `mesh.py`, `stable.py`, `gen.py` | error measures, one process per OpenSees model, splitting members, stability probe, random structures |
| `run_linear.py`, `run_random.py` | linear statics: 36 chosen structures (10 in 2D, 26 in 3D), then random ones |
| `run_second.py`, `run_random2.py` | P-Delta and buckling |
| `run_dynamic.py` | frequencies, shapes, effective masses, time histories, response spectra |
| `run_shells.py`, `run_slabs.py` | shell elements, slabs and walls with frames, plate vibration and buckling |
| `run_large.py`, `run_plastic.py` | large displacements, yielding sections, plastic collapse |
| `run_free_joints.py`, `free_joints.py` | random 3D frames with joints that turn freely, in every analysis, and a judge for them in numpy |
| `run_other.py` | diagrams, load cases, influence lines, moving loads, tension-only members, gaps, cables, foundations, stages, steady vibration |
| `findings.py` | the smallest model for every fault and trap |
| `deliberate_errors.py` | shows that the comparison notices small mistakes |
| `bricks.py` | the solid model that judges the curved shell strip |

## Agreement
Where both programs use the same theory on the same mesh the difference should be rounding, so 1e-6 of the largest value counts as
agreement. Where the theory differs (P-Delta inside a member, different shell elements) the comparison is at the converged answer.

## Differences the raw results show, and why
- **P-Delta, skew column with end moments:** the twist differs by 3.3 % however fine the mesh; everything else agrees. The engine lets the
  axial force change the twisting stiffness and OpenSees does not.
- **P-Delta, random frames:** 6 of 377 differ by more than 1 % with 4 pieces per member (worst 30 %, seed 324); they close as the mesh gets finer.
  A seventh (3D, seed 18) differs only in a turn of 4e-9 rad about an axis its joint is free to turn about, where any value is right.
- **Gable frame, large displacement:** axial force differs by 1.8 % with 16 pieces per member and halves with each finer mesh; movements by 0.07 %.
  With 48 or more pieces the engine needs a tolerance of 1e-7; at 1e-9 it says that it did not converge.
- **Whole members with released ends, vibration:** frequencies 3.3 % off and mode shapes in another order; with 4 pieces 0.2 % and matching.
- **Effective masses:** the engine matches the hand formula. OpenSees leaves out the mass shared with supports, so its own figure is up to 69 % away.
- **Plastic collapse:** the judge is the exact limit load. OpenSees finished 144 of 200 push-overs; 142 are within 0.03 % of it, and 113 and 92
  were stopped early (5.8 % and 1.3 % low). Pushed further, both come within 0.03 %.

## Conventions worked out on the way
- 3D: `asY` goes with `iy` (shear along local z) and `asZ` with `iz`; 2D `asY` goes with `iz`.
- 2D: the `angle` of an inclined roller turns clockwise from the global z axis; that of a spring turns anticlockwise.
- Forces: axial is positive in tension; shell moments have the opposite sign to OpenSees.
- P-Delta end shears are square to the member's original axis, not the displaced one.
- Masses: consistent, except that a member with any end release is lumped.
