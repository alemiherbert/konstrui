# Konstrui design engine: Phase 0

Phase 0 fixes the formats the design engine will be built on, and shows them working on three steel
members before any C# is written. Nothing here ships; it is the reference the phase 1 code is tested
against. Plan: [design engine plan](https://claude.ai/artifact/MjXHZg8YnGKQbAwwALLjnH).

## What to look at

1. **[`samples/03-column.docx`](samples/03-column.docx)**: column C1 as a Word report on the
   calcpadword *Design Calculation* template. Every number is a live Calcpad control or input field.
2. **The three traces** in [`samples/`](samples/), each with its Calcpad worksheet:
   | Sample | Member | Governing check | Utilisation |
   |---|---|---|---|
   | `01-restrained-beam` | UB 457x191x67, S355, 7.5 m, fully restrained | Bending, 6.2.5 | 0.600 |
   | `02-unrestrained-beam` | UB, 6 m, restrained at the ends only | Lateral-torsional buckling, 6.3.2 | 0.787 |
   | `03-column` | UC 254x254x73, 4.5 m, axial load and moment | Buckling interaction, 6.3.3 | 0.804 |
3. **[`spec/trace.md`](spec/trace.md)**: the trace format, for approval.
4. **[`spec/analysis-contract.md`](spec/analysis-contract.md)**: what Konstrui sends any engine and
   gets back.

## Files

| Path | What |
|---|---|
| `spec/` | The trace format and the engine contract, in words |
| `schema/` | JSON Schemas (Draft 2020-12) for the trace, the request, the answer, capabilities and the annex file |
| `annex/eurocode-uk.json` | UK National Annex values in one swappable file (21 values) |
| `samples/*.trace.json` | The three traces |
| `samples/*.cpd` | The same working as Calcpad worksheets |
| `samples/models/phase0-frame.json` | The sample frame as an engine request (two beams, one column) |
| `samples/models/phase0-frame.result.json` | Stabileo's answer, through the adapter |
| `samples/models/*.capabilities.json` | Capability lists for Stabileo and (planned) Kratos |
| `tools/phase0/` | Python used to make and check all of the above (stand-in for the C# engine) |

## Rebuild and check

```
python3 design/tools/phase0/stabileo_adapter.py design/samples/models/phase0-frame.json \
        design/samples/models/phase0-frame.result.json --engine target/release/konstrui-engine
python3 design/tools/phase0/build.py --template "<calcpadword>/templates/Design Calculation v4.dotx"
python3 design/tools/phase0/validate.py
python3 design/tools/phase0/test_phase0.py      # or: python3 -m pytest design/tools/phase0
```

`build.py` reads the forces from the engine answer, runs the checks, and writes the traces,
worksheets and Word report. `validate.py` checks every trace against the schema and redoes it:
each calc from its listed values, each decision's tests, each verdict and the governing check.
`test_phase0.py` tampers with traces, pushes the samples into cases the checks don't cover
(slender web, Class 4, high shear, a flange outside the buckling-curve table), reruns the
worksheets and the Word report with changed inputs, and feeds the adapter inputs it can't
handle; each must be caught or come out STOPPED, never PASS.
Needs Python 3 with `pint`, `lxml`, `jsonschema`.

## Not yet checked

- **Calcpad and Word were not run.** The worksheets and the report's Calcpad controls follow the
  syntax of the calcpadword templates, but neither Calcpad nor Calcpad for Word has run them; the
  report was previewed in LibreOffice only. Variable names to watch: `G_a`, `A_a`, `a_w` (renamed to
  avoid Calcpad units), and `f`, `n`, `Cl`, `η` used as subscripted names.
- **Annex values**: the 21 values were checked against the UK NA as remembered by the reviewer, not
  against the published PDF, which still has to be read once before Phase 1 relies on them.
- **Hand checks**: every formula, branch and number in the three samples was redone by hand (Dec 27
  review) and agrees to four figures; the Word report's controls were replayed in document order
  and give the trace's 45 values. Both use Phase 0's own Calcpad reader, not Calcpad itself.
- **Analysis values come from the engine**, so they differ slightly from a hand calc: beam B1's
  deflection under Q is 12.39 mm, not the bending-only 12.01 mm, because Stabileo includes shear
  deformation; the column moment is 37.89 kNm from the 227 mm eccentricity.
- The engine's own EN 1993 checks were not used as a cross-check here; that comes with the C#
  engine's tests.
