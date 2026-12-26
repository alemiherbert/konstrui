# Konstrui.Engine for .NET

A .NET 8 library that runs `konstrui-engine` (Konstrui's analysis engine as a separate program) and
talks to it. It has no Revit dependency, so the Revit add-in, tests and tools can all use it.

## What it does

- Starts the engine program on first use and keeps it running between analyses.
- Sends a model, waits for the answer and gives back typed results or the raw JSON.
- Tells a refused model apart from a crashed engine:
  - `EngineException`: the engine refused the request (bad model, unstable structure, a caught
    engine bug). `Code` says which (`EngineErrorCodes`), and the engine keeps running.
  - `EngineCrashedException`: the engine process died. `ExitCode` and `StderrTail` (its last lines
    of diagnostics) say why. The next call starts a new engine.
  - `EngineTimeoutException`: a request took longer than `RequestTimeout`. The engine is stopped
    straight away so it can't keep using the CPU, and the next call starts a new one.
  - Cancelling the token does the same and throws `OperationCanceledException`.
  - `EngineStartException`: the program is missing, exits at once, or isn't the engine.
- One request at a time per engine; callers on several threads are queued safely.
  `EnginePool` runs several engines for parallel work.
- On Windows the engine is tied to a job object, so it dies with the add-in even if Revit is
  killed.

## Use

```csharp
await using var engine = new EngineClient(new EngineClientOptions
{
    ExecutablePath = Path.Combine(addinFolder, "konstrui-engine.exe"),
    RequestTimeout = TimeSpan.FromMinutes(5),
    Log = line => Debug.WriteLine(line),
});

var results = await engine.Linear3dAsync(model);          // FrameModel3D → LinearResults3D
var buckling = await engine.Buckling3dAsync(model, numModes: 5);

// Any engine method, with raw JSON in and out:
using var raw = await engine.CallAsync("sectionProperties", inputJsonBytes);
using var doc = raw.Parse();
```

Typed classes cover 3D frame models (`FrameModel3D`) and linear, P-delta, buckling and modal
results. Everything else the engine offers (shells, plates, combinations, time history and the
rest; see `host/PROTOCOL.md`) is reachable through `CallAsync` with JSON.

Dispose an `EngineResult` when done: small answers borrow pooled memory.

## Options worth knowing

| Option | Default | Meaning |
|---|---|---|
| `RequestTimeout` | 10 minutes | Stop the engine if one request runs longer. |
| `StartupTimeout` | 15 seconds | Give up if the engine doesn't start and answer. |
| `RestartAutomatically` | true | Start a new engine on the next call after a crash or timeout. |
| `RecycleAboveBytes` | off | Replace the engine before the next call when it holds more memory than this, so one huge model doesn't keep memory pinned in a long Revit session. |
| `MaxRequestBytes` | 1 GiB | Refuse larger requests before sending them. |

## Test and benchmark

```bash
cargo build --release -p konstrui-engine-host        # from the repository root
dotnet test clients/dotnet/tests/Konstrui.Engine.Tests
dotnet run -c Release --project clients/dotnet/bench/Konstrui.Engine.Bench
```

The tests find the engine in `target/release` (or set `KONSTRUI_ENGINE_EXE`). Some tests use the
engine's test hooks (`KONSTRUI_ENGINE_TEST_HOOKS=1`) to crash, hang or flood it on purpose.

## Revit versions

The library targets .NET 8, which is what Revit 2025 and later run. Revit 2024 and earlier run
.NET Framework 4.8; supporting them needs a second build of this library for `net48`.
