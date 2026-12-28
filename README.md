# Konstrui

Konstrui is structural design software that will integrate with Autodesk Revit.

This repository holds Konstrui's analysis engine, a finite element engine for 2D and 3D structures
written in Rust and taken from [Stabileo](https://github.com/lambdaclass/stabileo), and the pieces
that let the Revit add-in use it:

- `konstrui-engine` (`host/`), the engine as a separate program. The add-in sends it a model as
  JSON and reads the results back. A crash in the engine ends that program, not Revit.
- `Konstrui.Engine` (`clients/dotnet/`), a .NET library that starts the program, sends requests,
  reads results, and handles timeouts, crashes and restarts.

## Where the engine came from

- Upstream: https://github.com/lambdaclass/stabileo
- Upstream commit: `6109b40718359d316edc806a5bf0807cef74f785` (2026-12-26)
- Upstream path: `engine/` (crate `dedaliano-engine`, version 0.6.2)
- Licence: GNU Affero General Public License v3.0 only. See [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md).

What was changed from upstream is listed in [NOTICE.md](NOTICE.md).

## Layout

| Path | What it is |
|---|---|
| `engine/src` | The engine: element library, solvers, loads, post-processing, section analysis, code checks |
| `engine/tests` | The engine's test suites (unit, integration, validation, reference, property, metamorphic) |
| `engine/tests/upstream` | Test data the engine's tests read that lived outside `engine/` upstream, kept under its upstream path |
| `engine/benches`, `engine/examples` | Benchmarks and small example programs |
| `benchmarks/opensees` | The engine compared with OpenSees on the same structures: scripts, results and what they show |
| `host` | `konstrui-engine`, the engine as a separate program, and its protocol ([PROTOCOL.md](host/PROTOCOL.md)) |
| `clients/dotnet` | The .NET client library, its tests and a benchmark |
| `.config/nextest.toml` | Test runner settings (one test reads it) |

## Build

Rust is pinned by `rust-toolchain.toml` (1.99.1); `rustup` installs it on first use.

```bash
cargo build -p dedaliano-engine --release
```

The library builds both as a Rust library (`rlib`) and a C-compatible dynamic library (`cdylib`).
Its current public bindings are for WebAssembly (`wasm-bindgen`); see "Next steps" below.

## Test

Some tests call `python3` to run small reference scripts (they use only the standard library).

```bash
cargo test -p dedaliano-engine                 # everything
cargo test -p dedaliano-engine --lib           # unit tests only
cargo test -p dedaliano-engine --test core     # one suite: core, integration, validation, reference, ...
```

`cargo nextest run` works too and uses `.config/nextest.toml`.

## Using the engine from .NET

```bash
cargo build --release -p konstrui-engine-host        # builds target/release/konstrui-engine(.exe)
dotnet test clients/dotnet/tests/Konstrui.Engine.Tests
```

```csharp
using Konstrui.Engine;
using Konstrui.Engine.Model;

await using var engine = new EngineClient(new EngineClientOptions { ExecutablePath = enginePath });

var model = new FrameModel3D();
model.AddMaterial(1, eMPa: 200_000, nu: 0.3);
model.AddSection(1, a: 0.01, iy: 1e-4, iz: 1e-4, j: 2e-4);
model.AddNode(1, 0, 0, 0);
model.AddNode(2, 4, 0, 0);
model.AddFrame(1, 1, 2, materialId: 1, sectionId: 1);
model.AddFixedSupport(1);
model.AddNodalLoad(2, fz: -10);

var results = await engine.Linear3dAsync(model);
double tipDeflection = results.Displacement(2).Uz;   // m
```

See [clients/dotnet/README.md](clients/dotnet/README.md) for the client and
[host/PROTOCOL.md](host/PROTOCOL.md) for the wire format and every analysis the engine offers.
