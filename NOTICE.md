# Notice

The analysis engine in `engine/` is a modified copy of the engine of **Stabileo**
(https://github.com/lambdaclass/stabileo), taken at upstream commit
`6109b40718359d316edc806a5bf0807cef74f785` (2026-12-26). Upstream credits the crate to the
"Dedaliano Team" (`engine/Cargo.toml`).

Stabileo is licensed under the GNU Affero General Public License, version 3 only
(`AGPL-3.0-only`). This copy and the changes to it are distributed under the same licence; the
full text is in [LICENSE](LICENSE).

## Changes from upstream (2026-12-26)

Removed (not part of the engine):

- Everything outside `engine/` in the upstream repository: the web app (`web/`), backends
  (`backend/`, `ai-backend/`, `connect/`), documentation and research material (`docs/`,
  `research/`, `specs/`), the Lean library (`lean/`), verification and testing tooling (`verify/`,
  `testing/`), scripts, infrastructure, Docker and Nix files, changelogs and branding.
- `engine/src/bin/stabileo_ida.rs`: a research command-line tool for incremental dynamic analysis
  runs, and its `[[bin]]` entry in `engine/Cargo.toml`.
- `engine/.cargo/config.toml` (a local linker setting that needs clang and mold),
  `engine/SHELL_FAMILY_FEASIBILITY.md`, `engine/README.md`, and `engine/Cargo.lock` (the
  workspace lock file at the repository root is used instead).
- Tests that only exercise upstream repository tooling, not the engine:
  - `engine/tests/gate_gaps.rs`: `issue_1508_snapshot_registration_must_apply_to_each_moved_field`
    (runs a Node script from the web app) and
    `issue_1489_case_file_consumers_and_disabled_benchmarks_are_gated` (runs a Python CI gate).
  - `engine/tests/fuzz_regressions.rs`: the four `issue_1120` / `issue_1191` / `issue_1882`
    OpenSees harness self-tests (run `testing/opensees/test_compare.py`).
  - `engine/tests/metamorphic/seeded_failures.rs`: `seeded_failure_reaches_nightly_findings`
    (runs `testing/scripts/nightly-models.py`).

Changed:

- `engine/tests/result_sites.rs`: the result-site generator no longer writes the web app's
  TypeScript and JSON copies of the key lists (the web app is gone); it writes only
  `engine/src/result_sites/keys.rs`. That file was regenerated: with the IDA tool removed, the
  keys `meta` and `worst_eres_20st_baseline_audit`, which only its types produced, dropped out.

Moved:

- Test data that the engine's tests read from outside `engine/` upstream now lives in
  `engine/tests/upstream/<its upstream path>`, and the paths in the tests and in `#[cfg(test)]`
  code were updated to match. No file contents were changed.

Added:

- A workspace `Cargo.toml` with `engine` as its only member, `README.md` and this notice.

## Changes for the engine program (2026-12-26)

Changed in `engine/`:

- `engine/src/postprocess/diagrams.rs` and `engine/src/postprocess/diagrams_3d.rs`:
  `try_compute_diagrams_2d` and `try_compute_diagrams_3d` are now `pub`, so the engine program in
  `host/` can call them directly (upstream reaches them only through the WebAssembly bindings).
- `engine/Cargo.toml`: the `[profile.release]` and `[profile.test]` sections were removed. Cargo
  ignores profiles in a workspace member, so they had no effect; the workspace `Cargo.toml` now
  sets the release profile (optimisation level 3, link-time optimisation, one codegen unit, panics
  that unwind so the engine program can catch them) and the test profile.

Added outside `engine/` (Konstrui's own code, same licence):

- `host/`: `konstrui-engine`, the engine as a separate program speaking framed JSON over standard
  input and output (`host/PROTOCOL.md`), with its tests.
- `clients/dotnet/`: the C# client library the Revit add-in uses to run that program, its tests and
  a benchmark.
