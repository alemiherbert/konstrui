# The engine protocol: `konstrui.engine` version 1

`konstrui-engine` is Konstrui's analysis engine as a separate program. A client (the Revit add-in,
through `clients/dotnet`) starts it once, sends it requests over its standard input, and reads
answers from its standard output. The engine program keeps running between requests, so start-up
costs are paid once. If it crashes, the client starts a new one; Revit is not affected.

## Frames

Every message, both ways, is one frame:

```
[ length: 4 bytes, unsigned, little-endian ][ body: `length` bytes of UTF-8 JSON ]
```

- One request gets exactly one answer, in order. Requests are handled one at a time.
- The largest request body is 1 GiB by default (`--max-frame-bytes N` changes it). A longer frame
  is read past without being stored and answered with `frame_too_large`; the stream stays usable.
- Standard output carries frames and nothing else. Anything the engine prints goes to standard
  error instead, so it can never corrupt an answer. Clients should read standard error and keep
  the last lines for crash reports.

## Requests

```json
{ "v": 1, "id": 42, "method": "linear3d", "params": { "input": { ... }, "options": { ... } } }
```

| Field | Meaning |
|---|---|
| `v` | Protocol version. Must be `1`; anything else gets `unsupported_version`. |
| `id` | Any unsigned 64-bit integer, echoed in the answer. |
| `method` | What to run (table below). |
| `params` | `input`: the model, in the engine's own JSON form. `options`: numbers some analyses need. Methods with no input take no `params`, `null` or `{}`. |

Unknown fields anywhere in the envelope are refused (`bad_request`), so a typo can't be silently
ignored. Options are refused when a method doesn't take them, when a required one is missing, or
when they are out of range.

| Option | Used by | Range |
|---|---|---|
| `maxIter` | `pdelta*`, `corotational*`, `cable*` | 1 to 10,000 |
| `tolerance` | same | positive and finite |
| `numModes` | `buckling*`, `modal*` | 1 to 1,000 |
| `nIncrements` | `corotational*` | 1 to 10,000 |

## Answers

Success:

```json
{ "v": 1, "id": 42, "ok": true, "result": { ... },
  "stats": { "parseMs": 1.2, "solveMs": 180.4, "writeMs": 3.9, "rssBytes": 52428800, "peakRssBytes": 54525952 } }
```

Failure:

```json
{ "v": 1, "id": 42, "ok": false,
  "error": { "code": "invalid_input", "message": "elements.7: node 12 does not exist", "details": [ ... ] },
  "stats": { ... } }
```

`id` is `null` only when the request was too broken to read one. `details` is present when the
engine gave structured diagnostics. `stats` always comes last; `rssBytes` and `peakRssBytes` are the
engine process's memory now and at its highest (missing where the system doesn't report them).

| Code | Meaning | Engine still running? |
|---|---|---|
| `bad_request` | Not a frame of valid JSON, or the envelope is wrong (missing or unknown fields, bad `id`). | Yes |
| `unsupported_version` | `v` isn't 1. | Yes |
| `unknown_method` | No such method. | Yes |
| `invalid_input` | The model or options were refused before solving. | Yes |
| `analysis_failed` | The engine ran and reported a failure (for example an unstable structure). | Yes |
| `internal_panic` | A bug inside the engine was caught. The message names where. | Yes |
| `frame_too_large` | The request was over the size limit. | Yes |

A crash the engine can't catch (an abort, running out of memory, being killed) ends the process.
The client sees the stream close, reports a crash with the engine's last standard error lines, and
starts a new engine for the next request.

## Units

Length m, force kN, time s, elastic modulus MPa, angles radians. `engine.info` reports these.
Results come back in the same units (stresses in kN/m² unless a result says otherwise).

## Methods

| Method | `input` is | Options |
|---|---|---|
| `engine.info` | (none) | |
| `ping` | (none) | |
| `shutdown` | (none): answers, then the engine exits with code 0 | |
| `linear3d` / `linear2d` | 3D / 2D model | |
| `multiCase3d` / `multiCase2d` | model with several load cases | |
| `pdelta3d` / `pdelta2d` | model | `maxIter`, `tolerance` |
| `buckling3d` / `buckling2d` | model | `numModes` |
| `modal3d` / `modal2d` | `{ "solver": model, "densities": { "<material id>": kg/m³ } }` | `numModes` |
| `spectral3d` / `spectral2d` | response spectrum input | |
| `timeHistory3d` / `timeHistory2d` | time history input | |
| `movingLoads3d` / `movingLoads2d` | moving load input | |
| `plastic3d` / `plastic2d` | plastic analysis input | |
| `corotational3d` / `corotational2d` | model | `maxIter`, `tolerance`, `nIncrements` |
| `nonlinearMaterial3d` / `nonlinearMaterial2d` | nonlinear material input | |
| `staged3d` / `staged2d` | construction stage input | |
| `cable3d` / `cable2d` | `{ "solver": model, "densities", "pretension" }` | `maxIter`, `tolerance` |
| `kinematics3d` / `kinematics2d` | model: mechanism and stability check | |
| `diagrams3d` / `diagrams2d` | `{ "input": model, "results": linear results }` | |
| `combine3d` / `combine2d` | load combination input | |
| `envelope3d` / `envelope2d` | list of results | |
| `winkler3d` / `winkler2d`, `ssi3d` / `ssi2d` | foundation and soil-structure input | |
| `influenceLine3d` / `influenceLine2d`, `influenceMatrix3d` | influence line input | |
| `constrained3d`, `contact3d`, `harmonic3d` | constraint, contact and harmonic inputs | |
| `imperfections3d` | `{ "solver": model, "imperfections": ... }` | |
| `fiberNonlinear3d`, `creepShrinkage3d` | fibre section and creep inputs | |
| `sanityReview` | model: review for modelling mistakes | |
| `sectionProperties` | section geometry | |

The input types are the engine's own (`engine/src/types`, `engine/src/solver`); the 3D model is
`ElasticInput3D` (`engine/src/types/units.rs`). `engine.info` lists every method the running engine
offers. The C# client has typed classes for 3D frame models and for linear, P-delta, buckling and
modal results; every other method can be called with raw JSON.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Standard input closed between frames, or after `shutdown`. |
| 2 | Bad command-line arguments. |
| 3 | Standard input failed or ended in the middle of a frame. |
| 4 | Standard output failed (the client went away). |

## Testing hooks

With the environment variable `KONSTRUI_ENGINE_TEST_HOOKS=1`, these methods exist so tests can
cause failures on purpose. Without it they are unknown methods.

`test.panic {text}`, `test.abort`, `test.exit {code}`, `test.sleep {ms}`, `test.allocate {bytes}`,
`test.print {text}` (prints to standard output, which goes to standard error), `test.echo` (answers
with its params).

## Changing the protocol

Adding a method or an optional result field is not a version change. Changing or removing anything
a client relies on means `v: 2`; an engine that only speaks version 1 answers a version 2 request
with `unsupported_version`, and the C# client checks `protocolVersion` from `engine.info` when it
starts the engine.
