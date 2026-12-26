# Konstrui

Konstrui is structural design software that will integrate with Autodesk Revit.

This repository currently holds Konstrui's analysis engine: a finite element engine for
2D and 3D structures, written in Rust, taken from [Stabileo](https://github.com/lambdaclass/stabileo)
with everything that isn't the engine removed.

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

## Next steps

The engine is not .NET. A C# Revit add-in can talk to it in two main ways:

1. **Native library over a C ABI**: add a small `extern "C"` layer (JSON in, JSON out) and call it
   from C# with P/Invoke. Fast, in process, one DLL shipped beside the add-in.
2. **Separate process**: a small command-line or local server wrapper around the engine that the
   add-in starts and talks to over stdin/stdout or a pipe. Slower per call, but a crash in the
   engine can't take Revit down.
