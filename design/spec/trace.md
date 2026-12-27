# The design trace: `konstrui.trace` version 1

A trace is the full working of every design check Konstrui runs, written as data. The Word
report, the Calcpad worksheet, the Revit check card and any later audit are all drawn from it,
so they can never disagree. Schema: [`../schema/trace.schema.json`](../schema/trace.schema.json).
Samples: [`../samples/`](../samples/).

The rule behind it: **a reader should be able to redo every number with a calculator and the
trace alone.** So every input says where it came from, every calculation lists the values it
used, and every choice between rules is written down as a step, with the test that decided it.

## Shape

```
trace
├─ format: "konstrui.trace", version: 1
├─ run            one analysis-and-design run
│  ├─ id, created, konstrui (version)
│  ├─ model       name, file (and later the Revit document and its hash)
│  ├─ engine      name, version, method
│  ├─ codes       the standards checked against
│  ├─ annex       id, file, sha256 of the annex file used (with LF line endings)
│  ├─ load_cases  id, name, kind, category
│  └─ combinations id, name, limit_state, factors {case: factor}, basis, clause
└─ members[]
   ├─ id, revit_id, kind, name, description, section {designation, grade, table}, length
   ├─ inputs[]    symbol, label, value, unit, group, source
   ├─ checks[]
   │  ├─ id, title, clause, combination, location {x, unit, note}
   │  ├─ steps[]  calc | lookup | decision | note | verdict
   │  └─ result   verdict, text, utilisation {symbol, value}
   └─ summary     governing (check id), utilisation, verdict
```

## Inputs

Every value a check uses that is not worked out inside the trace is an input, and every input has
exactly one source:

| `source.kind` | Means | Fields |
|---|---|---|
| `section` | From the section table | `table`, `designation`, `property` |
| `annex` | A Nationally Determined Parameter from the annex file | `key` (as in the file), `clause`, `select` (which row, when the value comes from a table) |
| `code` | A fixed value the Eurocode itself gives | `clause` |
| `model` | Read from the Revit model | `element` (element id), `parameter` |
| `analysis` | A force or deflection from the engine | `engine`, `combination`, `quantity` (`N`, `Vy`, `Vz`, `T`, `My`, `Mz`, `dy`, `dz`), `station {x, unit}`, `note` |
| `setting` | A design setting on the member (restraints, buckling lengths) | `note` |
| `reference` | A published design aid (SCI NCCI, tables) | `document`, `item` |
| `user` | An engineer's override, made in Konstrui | `by`, `reason`, `replaces` (the value it replaced) |

`group` puts each input under Materials, Geometry or Loads in the report, matching the calcpadword
template's Design inputs section.

## Symbols, units and formulas

- **Symbols** are Calcpad variable names: a letter or Greek letter, then an optional subscript
  after `_`; commas are allowed in the subscript (`N_pl,Rd`, `λ_LT,0`). One symbol is defined once
  per member; redefining it is an error.
- **Units** are Calcpad units (`MPa`, `mm`, `cm^4`, `kN`, `kNm`, `dm^6`), or empty for a pure number.
- **Formulas** are single Calcpad expressions, with `;` between function arguments
  (`min(a; b)`), `≤ ≥ ≡` for tests, and `and(…)`, `or(…)`. A calc step's `unit` is the unit its
  result is shown in, the same as `|unit` on a Calcpad line.
- Names that clash with Calcpad units are avoided: shear modulus is `G_a`, gross area `A_a`, the
  web share in 6.2.9.1 is `a_w`.
- Ratios are formed from like units (`λ = sqrt(N_Rk/N_cr)`, both in kN), so the substituted line
  shows numbers that cancel cleanly.

## Steps

Every step has `n` (its number within the check) and `kind`.

**`calc`**: `symbol = formula`, shown in `unit`. `uses` lists every value the formula needed, each
with `from`: `input`, or `<check id>/<step n>` for a result worked out earlier. `result` is the
value in `unit`. `clause` cites the code.

```json
{"n": 1, "kind": "calc", "label": "Design plastic resistance to compression",
 "symbol": "N_pl,Rd", "formula": "A_a*f_y/γ_M0", "unit": "kN",
 "uses": [{"symbol": "A_a", "value": 93.1, "unit": "cm^2", "from": "input"},
          {"symbol": "f_y", "value": 355, "unit": "MPa", "from": "input"},
          {"symbol": "γ_M0", "value": 1, "unit": "", "from": "input"}],
 "result": 3305.05, "clause": "6.2.4(2), eq. 6.10"}
```

**`decision`**: a choice between rules. `branches` are tried in order; each has a `test`
(left out on the last, catch-all branch), the `text` printed when it is taken, and optional
`sets`: symbols the branch defines, either a fixed `value` or a `formula` (evaluated only on the
branch taken). `chosen` is the index of the branch taken. Every branch is kept, so a reader sees
what would have happened and why it didn't.

```json
{"n": 7, "kind": "decision", "label": "Which buckling curves for a rolled I or H section?",
 "branches": [
   {"test": "and(h/b > 1.2; t_f ≤ 40mm)", "text": "…curve a about y-y, curve b about z-z.",
    "sets": [{"symbol": "α_y", "label": "Imperfection factor, y-y", "unit": "", "value": 0.21}, …]},
   {"test": "and(h/b ≤ 1.2; t_f ≤ 100mm)", "text": "…curve b about y-y, curve c about z-z.", "sets": […]},
   {"text": "Outside these rows: choose the curves by hand from Table 6.2."}],
 "chosen": 1, "uses": […], "clause": "Table 6.2 and Table 6.1"}
```

**`lookup`**: a value read from a table inside the check (`table`, `key`, `result`).

**`note`**: a statement the check rests on that is not a calculation ("the web is taken as wholly
in compression, which is safe").

**`verdict`**: the end of a check: `test` (`η ≤ 1`), `outcome`, and the `pass` and `fail` texts.
The text printed is the one the outcome picks. The test is always the check's utilisation symbol
followed by `≤ 1`; a checker refuses any other threshold.

A decision branch can carry `"stop": true` instead of `sets`. It marks a case the engine does not
cover (a Class 4 section, a slender web, high shear, a section outside the buckling-curve table).
If that branch is taken, the check ends there with result `stopped`, and nothing after it is
worked out. A check that cannot be evaluated is never reported as a pass.

Every number in a trace is finite. NaN and Infinity are not JSON, and a writer must refuse them
(Python: `allow_nan=False`) rather than write them.

## Results and summary

Each check's `result` has the verdict (`pass`, `fail`, `info` for a check that rates nothing,
such as classification, or `stopped` when a branch ends the check, such as a Class 4 section),
the line printed, and the utilisation symbol and value. A `pass` or `fail` result carries a
utilisation; `info` and `stopped` results carry none.

The member's `summary` follows one rule, in this order:

1. `fail` if any check failed;
2. otherwise `stopped` if any check stopped, or if no check is rated;
3. otherwise `pass`.

`governing` and `utilisation` name the rated check with the highest utilisation, or are `null`
when no check is rated. A member with one stopped check never shows as passing, whatever the
other utilisations are. The worksheet and the Word report follow the same rule: each check that
can stop sets a hidden `Stop_n` flag, so a rerun in Calcpad or Calcpad for Word that takes a stop
branch prints STOPPED for that check and the member, not PASS.

## What is drawn from it

| Output | How |
|---|---|
| Calcpad worksheet (`.cpd`) | Inputs as `name = ? {value}unit`, each calc as one line, each decision as `#if … #else if … #else … #end if`, each verdict as a PASS/FAIL `#if`. Runs as is in Calcpad. |
| Word report | The calcpadword Design Calculation template, filled: inputs as Calcpad for Word input fields, calcs as inline Calcpad controls, decisions, verdicts and the results table as Calcpad blocks. Every control carries its Calcpad source, so Calcpad for Word can recalculate the whole report after an input is changed. |
| Check card in Revit | `summary` and each check's `result`. |

## Checks on a trace

`design/tools/phase0/validate.py` checks a trace against the schema, then redoes it: every calc is
evaluated again from its `uses`, every `uses` entry must match the input or earlier step it names
(value and unit), every decision's tests must pick the branch recorded, every verdict must match its
test and the check's result, step numbers must run 1 to n with nothing after the end of a check,
symbols are defined once, ids and combinations must exist, and the summary must follow the rule
above. `design/tools/phase0/test_phase0.py` tampers with traces and inputs to show each of these
is caught. The C# design engine will run the same checks in its tests.

## Versioning

`version` goes up only for a change an older reader can't skip. New optional fields keep version 1.
