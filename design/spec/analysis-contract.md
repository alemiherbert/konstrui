# The engine contract: `konstrui.analysis` version 1

Konstrui models, combines loads and designs; engines only analyse. This is what Konstrui sends any
engine and what it expects back, so Stabileo, Kratos and later engines (OpenSees, ETABS, SAP2000)
are interchangeable behind one adapter each. The adapter is the only engine-specific code.

Schemas: [request](../schema/analysis-request.schema.json),
[answer](../schema/analysis-result.schema.json),
[capabilities](../schema/capabilities.schema.json).
Sample: [`../samples/models/phase0-frame.json`](../samples/models/phase0-frame.json) and its answer
from Stabileo, [`phase0-frame.result.json`](../samples/models/phase0-frame.result.json).

## Transport

The same framing as the engine program ([`host/PROTOCOL.md`](../../host/PROTOCOL.md)): a 4-byte
little-endian length, then UTF-8 JSON, over the adapter's standard input and output. Two methods:

| Method | Params | Answer |
|---|---|---|
| `capabilities` | none | a `konstrui.capabilities` object |
| `analyse` | a `konstrui.analysis` request | a `konstrui.analysis-result` answer |

Errors use the engine program's error object and codes. An adapter that refuses part of a request
(a load type or analysis it lacks) answers `invalid_input` and names it; it never drops it silently.

## Units, axes and signs

- **Units** are fixed in version 1: m, kN, kNm, MPa for E and G, kg/m³ for density. Section
  properties are m-based (m², m⁴, m⁶).
- **Global axes**: z is up. Loads in −z act downwards.
- **Member axes**: local x runs from `start` to `end`. Local z is up, in the vertical plane through
  x; for a vertical member it points along global X. A member counts as vertical when the z
  part of its unit direction is above 0.999 (within about 2.6° of vertical); a member just inside
  that line gets its local z from global X, one just outside from global z, so a near-vertical
  member's y and z axes swap across it. Give `orientation.local_z` for members near vertical. `orientation.local_z` overrides that
  direction (Revit's cross-section rotation). Local y = z × x. y is the section's major axis, so
  `My` and `Iy` are major-axis bending.
- **Member forces** at a station are the internal forces there, in member axes:
  - `N` positive in tension.
  - `My` positive when the local −z face is in tension (sagging for a beam); `Mz` likewise for −y.
  - `Vz`, `Vy` are the shears that go with them (`dMy/dx = Vz`).
  - `T` is the torsion.
- **Member deflections** `dy`, `dz` are along local y and z, relative to the straight line between
  the member's displaced ends: the number an L/360 check needs. For a cantilever that line runs
  through the fixed end and the displaced tip, so `dz` at the tip is zero; a cantilever's tip
  deflection (the L/180 check) has to be read from the global displacement of the tip node, minus
  any movement of the support, not from `dz`.
- Displacements and reactions are global: `ux uy uz` in m, `rx ry rz` in radians, reactions in kN
  and kNm.

## Request

```
units          {length: m, force: kN, stress: MPa}
model
  nodes        id, x, y, z
  materials    id, E, G, nu, density
  sections     id, A, Iy, Iz, J, Iw, Avy, Avz
  members      id, revit_id, start, end, material, section,
               releases {start, end: {N, T, My, Mz}}, orientation {local_z | roll}, offsets
  supports     node, fix [ux uy uz rx ry rz], springs {dof: stiffness}
  shells       id, nodes (3 or 4), material, thickness        (optional)
load_cases     id, name, kind, category, self_weight, loads[]
  node           node, f [fx fy fz], m [mx my mz]              (global)
  member_line    member, axis, q, q_end, from, to              (kN/m)
  member_point   member, axis, p, at
  shell_pressure shell, pressure
analysis
  kind           linear | pdelta
  combinations   id, factors {case: factor}       (built by Konstrui from EN 1990 and the annex)
  stations       per_member (evenly spaced, ends included), at {member: [x…]}
  pdelta         max_iterations, tolerance
  modal          modes, mass_from {case: factor}
  buckling       modes, combination
  results        displacements | reactions | member_forces | member_deflections | shell_forces
```

Ids are strings. Konstrui uses Revit element ids for members and shells, and its own ids for nodes.

## Answer

```
engine     name, version, adapter
results[]  one per load case (case) and one per combination (combination)
  displacements  node, ux uy uz rx ry rz
  reactions      node, f, m
  members        id, stations [{x, N, Vy, Vz, T, My, Mz, dy, dz}]
  converged, iterations                       (pdelta)
modal[]    mode, frequency, mass_ratio, shape
buckling[] mode, factor (α_cr), shape
warnings[]
```

For `linear`, the adapter may solve each case and add up the combinations itself (as the Phase 0
adapter does) or let the engine combine. For `pdelta`, each combination is solved on its own,
because P-delta results don't add.

## Capabilities

An adapter declares what its engine can do, so Konstrui only offers what will run:

```json
{"format": "konstrui.capabilities", "version": 1,
 "engine": {"name": "stabileo", "licence": "AGPL-3.0"},
 "analyses": ["linear", "pdelta", "modal", "buckling"],
 "elements": ["frame", "truss", "shell3", "shell4"],
 "loads": ["node", "member_line", "member_point", "shell_pressure", "self_weight"],
 "features": {"releases": true, "springs": true, "offsets": false,
              "shear_deformation": true, "warping": false, "member_loads_exact": true}}
```

`member_loads_exact: false` tells Konstrui the engine lumps member loads at nodes (Kratos, from the
engine comparison), so the adapter must split members finely enough or add the fixed-end forces
back.

## Stabileo mapping

How the Phase 0 adapter ([`../tools/phase0/stabileo_adapter.py`](../tools/phase0/stabileo_adapter.py))
meets the contract with no change to the engine:

| Contract | Stabileo (`SolverInput3D`) | Note |
|---|---|---|
| node id (string) | `nodes` key and `id` (integer) | Numbered in order; the adapter keeps the map. |
| material E, nu | `materials.e` (MPa), `nu` | |
| section A, Iy, Iz, J, Iw | `a`, `iy`, `iz`, `j`, `cw` | m-based in both. |
| section Avz | `asY` | Stabileo pairs `asY` with `Iy` (shear along local z). |
| section Avy | `asZ` | …and `asZ` with `Iz`. Easy to swap by mistake. |
| member | a chain of `frame` elements | Split at the stations, so forces at every station are exact element-end forces. |
| local z | `localYx/Yy/Yz` | The adapter works out local y = z × x and passes it. |
| releases start/end | `releaseTStart`, `releaseMyStart`, `releaseMzStart`, …End | On the first and last element of the chain. |
| support fix | `rx ry rz rrx rry rrz` | |
| node load | `nodal` {fx…mz} | |
| member_line | `distributed` {qXI, qXJ, qYI, qYJ, qZI, qZJ} on each element | Projected onto member axes by the adapter. |
| linear | `linear3d` per load case | Combinations added up in the adapter. |
| pdelta | `pdelta3d` per combination | |
| modal, buckling | `modal3d` (`densities`), `buckling3d` (`numModes`) | |
| member forces | `elementForces` start/end | Stabileo's signs already match Konstrui's (checked on the sample frame: sagging `My` positive, compression `N` negative). |

Run on the sample frame, Stabileo gives the closed-form values exactly: beam B1 under C2,
`My` = 312.891 kNm at mid-span and `Vz` = 166.875 kN at the supports; column C1, `N` = −1400 kN.
Beam B1's mid-span deflection under Q is 12.39 mm, 3% more than the bending-only 12.01 mm,
because Stabileo includes shear deformation (Avz given).
