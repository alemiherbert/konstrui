//! The methods the host answers. Each analysis method takes `params = { "input": <the engine's
//! own input record>, "options": {...} }` and returns the engine's own result record, written
//! exactly as the engine's JSON exports write it (`boundary::outgoing`: a non-finite number
//! refuses the result instead of turning into `null`).
//!
//! The input records are the engine's: SI units of metres, kilonewtons and seconds, with elastic
//! modulus in MPa (see `engine/src/types/units.rs`).

use crate::{codes, ms_since, Config, MethodError, Timings, HOST_VERSION, PROTOCOL, PROTOCOL_VERSION};
use dedaliano_engine::{boundary, postprocess, result_sites, sanity, section, solver, types};
use serde::de::DeserializeOwned;
use serde::{Deserialize, Serialize};
use serde_json::value::RawValue;
use std::time::Instant;

pub(crate) type Run = fn(Option<&RawValue>, &mut Vec<u8>, &mut Timings, &Config) -> Result<(), MethodError>;

pub(crate) struct Method {
    pub name: &'static str,
    pub run: Run,
    /// Only with `Config::test_hooks`.
    pub test_only: bool,
    /// The host exits after answering.
    pub shutdown: bool,
}

const fn m(name: &'static str, run: Run) -> Method {
    Method { name, run, test_only: false, shutdown: false }
}

const fn t(name: &'static str, run: Run) -> Method {
    Method { name, run, test_only: true, shutdown: false }
}

pub(crate) fn find(name: &str, config: &Config) -> Option<&'static Method> {
    METHODS.iter().find(|m| m.name == name && (!m.test_only || config.test_hooks))
}

/// Names of the methods this host answers (without the test hooks).
pub fn method_names() -> Vec<&'static str> {
    METHODS.iter().filter(|m| !m.test_only).map(|m| m.name).collect()
}

// ---------------------------------------------------------------------------------------------
// Options

/// Solver settings beside the input. Each method lists the ones it needs; any other is refused,
/// so a misspelt or misplaced setting is never silently ignored.
/// Most iterations a nonlinear method may be asked for.
pub const MAX_ITER_LIMIT: usize = 10_000;
/// Most modes a modal or buckling run may be asked for.
pub const NUM_MODES_LIMIT: usize = 1_000;
/// Most load increments a co-rotational run may be asked for.
pub const N_INCREMENTS_LIMIT: usize = 10_000;

#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub(crate) struct Options {
    max_iter: Option<usize>,
    tolerance: Option<f64>,
    num_modes: Option<usize>,
    n_increments: Option<usize>,
}

#[derive(Clone, Copy, PartialEq)]
enum Opt {
    MaxIter,
    Tolerance,
    NumModes,
    NIncrements,
}

impl Opt {
    fn name(self) -> &'static str {
        match self {
            Opt::MaxIter => "maxIter",
            Opt::Tolerance => "tolerance",
            Opt::NumModes => "numModes",
            Opt::NIncrements => "nIncrements",
        }
    }
}

impl Options {
    fn given(&self) -> Vec<Opt> {
        let mut v = vec![];
        if self.max_iter.is_some() { v.push(Opt::MaxIter) }
        if self.tolerance.is_some() { v.push(Opt::Tolerance) }
        if self.num_modes.is_some() { v.push(Opt::NumModes) }
        if self.n_increments.is_some() { v.push(Opt::NIncrements) }
        v
    }

    /// Checks that exactly the `needed` options are present and in range.
    fn check(&self, needed: &[Opt]) -> Result<(), MethodError> {
        for o in self.given() {
            if !needed.contains(&o) {
                return Err(invalid(format!("options.{} is not used by this method", o.name())));
            }
        }
        for &o in needed {
            if !self.given().contains(&o) {
                return Err(invalid(format!("options.{} is required by this method", o.name())));
            }
        }
        if let Some(t) = self.tolerance {
            if !(t.is_finite() && t > 0.0) {
                return Err(invalid("options.tolerance must be a positive, finite number"));
            }
        }
        // Upper limits keep a typo (or a stray u64::MAX) from turning into a solve that never ends.
        // They sit far above anything a real model needs.
        for (o, v, most) in [
            (Opt::MaxIter, self.max_iter, MAX_ITER_LIMIT),
            (Opt::NumModes, self.num_modes, NUM_MODES_LIMIT),
            (Opt::NIncrements, self.n_increments, N_INCREMENTS_LIMIT),
        ] {
            match v {
                Some(0) => return Err(invalid(format!("options.{} must be at least 1", o.name()))),
                Some(n) if n > most => return Err(invalid(format!("options.{} must be at most {most}", o.name()))),
                _ => {}
            }
        }
        Ok(())
    }

    fn max_iter(&self) -> usize { self.max_iter.unwrap_or_default() }
    fn tolerance(&self) -> f64 { self.tolerance.unwrap_or_default() }
    fn num_modes(&self) -> usize { self.num_modes.unwrap_or_default() }
    fn n_increments(&self) -> usize { self.n_increments.unwrap_or_default() }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Params<T> {
    input: T,
    #[serde(default)]
    options: Options,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct RawParams<'a> {
    #[serde(borrow)]
    input: &'a RawValue,
    #[serde(default)]
    options: Options,
}

fn invalid(message: impl Into<String>) -> MethodError {
    MethodError::new(codes::INVALID_INPUT, message)
}

fn require(params: Option<&RawValue>) -> Result<&RawValue, MethodError> {
    params.ok_or_else(|| invalid("params is required: { \"input\": ..., \"options\": {...} }"))
}

// ---------------------------------------------------------------------------------------------
// Running an analysis

/// Writes a result the way the engine's JSON exports do.
fn write_result<R: Serialize + ?Sized>(out: &mut Vec<u8>, result: &R, timings: &mut Timings) -> Result<(), MethodError> {
    let t = Instant::now();
    let lifted = boundary::outgoing(result).map_err(MethodError::engine)?;
    let written = match lifted {
        None => serde_json::to_writer(&mut *out, result),
        Some(v) => serde_json::to_writer(&mut *out, &v),
    };
    written.map_err(|e| MethodError::new(codes::ANALYSIS_FAILED, format!("Serialize error: {e}")))?;
    timings.write_ms = ms_since(t);
    Ok(())
}

/// Parses `params` as `{ input: T, options }`, checks the options, solves and writes.
fn analysis<T: DeserializeOwned, R: Serialize>(
    params: Option<&RawValue>,
    out: &mut Vec<u8>,
    timings: &mut Timings,
    needed: &[Opt],
    solve: impl FnOnce(T, &Options) -> Result<R, String>,
) -> Result<(), MethodError> {
    let raw = require(params)?;
    let t = Instant::now();
    let p: Params<T> = serde_json::from_str(raw.get()).map_err(|e| invalid(format!("Invalid params: {e}")))?;
    timings.parse_ms = ms_since(t);
    p.options.check(needed)?;
    let t = Instant::now();
    let result = solve(p.input, &p.options).map_err(MethodError::engine)?;
    timings.solve_ms = ms_since(t);
    write_result(out, &result, timings)
}

/// Like [`analysis`] for the engine functions that read the input's JSON text themselves.
fn analysis_text<R: Serialize>(
    params: Option<&RawValue>,
    out: &mut Vec<u8>,
    timings: &mut Timings,
    needed: &[Opt],
    solve: impl FnOnce(&str, &Options) -> Result<R, String>,
) -> Result<(), MethodError> {
    let raw = require(params)?;
    let t = Instant::now();
    let p: RawParams = serde_json::from_str(raw.get()).map_err(|e| invalid(format!("Invalid params: {e}")))?;
    timings.parse_ms = ms_since(t);
    p.options.check(needed)?;
    let t = Instant::now();
    let result = solve(p.input.get(), &p.options).map_err(MethodError::engine)?;
    timings.solve_ms = ms_since(t);
    write_result(out, &result, timings)
}

/// Writes JSON `null` for an analysis that has nothing to return (an empty combination).
#[derive(Serialize)]
#[serde(untagged)]
enum OrNull<R> {
    Some(R),
    Null(()),
}

impl<R> From<Option<R>> for OrNull<R> {
    fn from(v: Option<R>) -> Self {
        match v {
            Some(r) => OrNull::Some(r),
            None => OrNull::Null(()),
        }
    }
}

use Opt::*;
use types::units::{ElasticInput2D, ElasticInput3D};

macro_rules! analysis_fn {
    ($name:ident, $input:ty, [$($opt:expr),*], |$i:ident, $o:ident| $body:expr) => {
        fn $name(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
            #[allow(unused_variables)]
            analysis::<$input, _>(p, out, t, &[$($opt),*], |$i, $o| $body)
        }
    };
}

// ---------------------------------------------------------------------------------------------
// 3D analyses

analysis_fn!(linear_3d, ElasticInput3D, [], |i, o| solver::linear::solve_3d(&i.into_legacy()).map(|r| r.into_typed()));
analysis_fn!(multi_case_3d, solver::load_cases::MultiCaseInput3D, [], |i, o| solver::load_cases::solve_multi_case_3d(&i));
analysis_fn!(pdelta_3d, ElasticInput3D, [MaxIter, Tolerance], |i, o| solver::pdelta::solve_pdelta_3d(&i.into_legacy(), o.max_iter(), o.tolerance()));
analysis_fn!(buckling_3d, ElasticInput3D, [NumModes], |i, o| solver::buckling::solve_buckling_3d(&i.into_legacy(), o.num_modes()));
analysis_fn!(modal_3d, types::ModalInput3D, [NumModes], |i, o| solver::modal::solve_modal_3d(&i.solver, &i.densities, o.num_modes()));
analysis_fn!(spectral_3d, types::SpectralInput3D, [], |i, o| solver::spectral::solve_spectral_3d(&i));
analysis_fn!(time_history_3d, types::TimeHistoryInput3D, [], |i, o| solver::time_integration::solve_time_history_3d(&i));
analysis_fn!(moving_loads_3d, types::MovingLoadInput3D, [], |i, o| solver::moving_loads::solve_moving_loads_3d(&i));
analysis_fn!(plastic_3d, types::PlasticInput3D, [], |i, o| solver::plastic::solve_plastic_3d(&i));
analysis_fn!(corotational_3d, ElasticInput3D, [MaxIter, Tolerance, NIncrements], |i, o| solver::corotational::solve_corotational_3d(
    &i.into_legacy(), o.max_iter(), o.tolerance(), o.n_increments(), false));
analysis_fn!(nonlinear_material_3d, types::NonlinearMaterialInput3D, [], |i, o| solver::material_nonlinear::solve_nonlinear_material_3d(&i));
analysis_fn!(cable_3d, types::CableInput<ElasticInput3D>, [MaxIter, Tolerance], |i, o| {
    let types::CableInput { solver: model, densities, pretension } = i;
    solver::cable::solve_cable_3d_pretensioned(&model.into_legacy(), &densities, &pretension, o.max_iter(), o.tolerance())
});
analysis_fn!(kinematics_3d, ElasticInput3D, [], |i, o| Ok::<_, String>(solver::kinematic::analyze_kinematics_3d(&i.into_legacy())));
analysis_fn!(diagrams_3d, types::AnalysisResults3D, [], |i, o| {
    for ef in &i.element_forces {
        postprocess::diagrams_3d::validate_diagram_input_3d(ef)?;
    }
    postprocess::diagrams_3d::try_compute_diagrams_3d(&i)
});
analysis_fn!(combine_3d, postprocess::combinations::CombinationInput3D, [], |i, o| {
    postprocess::combinations::combine_results_3d(&i).map(|r| OrNull::from(r.map(|r| r.into_typed())))
});
analysis_fn!(envelope_3d, Vec<types::AnalysisResults3D>, [], |i, o| {
    if i.is_empty() { Ok(OrNull::Null(())) } else { postprocess::combinations::compute_envelope_3d(&i).map(OrNull::Some) }
});
analysis_fn!(winkler_3d, solver::winkler::WinklerInput3D, [], |i, o| solver::winkler::solve_winkler_3d(&i));
analysis_fn!(ssi_3d, solver::ssi::SSIInput3D, [], |i, o| solver::ssi::solve_ssi_3d(&i));
analysis_fn!(influence_line_3d, postprocess::influence::InfluenceLineInput3D, [], |i, o| postprocess::influence::compute_influence_line_3d(&i));
analysis_fn!(influence_matrix_3d, postprocess::influence::InfluenceMatrixInput3D, [], |i, o| postprocess::influence::compute_influence_matrix_3d(&i));
analysis_fn!(constrained_3d, solver::constraints::ConstrainedInput3D, [], |i, o| solver::constraints::solve_constrained_3d(&i));
analysis_fn!(contact_3d, solver::contact::ContactInput3D, [], |i, o| solver::contact::solve_contact_3d(&i));
analysis_fn!(harmonic_3d, solver::harmonic::HarmonicInput3D, [], |i, o| solver::harmonic::solve_harmonic_3d(&i));
analysis_fn!(fiber_nonlinear_3d, solver::fiber_nonlinear::FiberNonlinearInput3D, [], |i, o| solver::fiber_nonlinear::solve_fiber_nonlinear_3d(&i));
analysis_fn!(creep_shrinkage_3d, solver::creep_shrinkage::CreepShrinkageInput3D, [], |i, o| solver::creep_shrinkage::solve_creep_shrinkage_3d(&i));

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ImperfectionsInput3D {
    #[serde(deserialize_with = "types::units::deserialize_input_3d")]
    solver: types::SolverInput3D,
    imperfections: types::ImperfectionInput,
}
analysis_fn!(imperfections_3d, ImperfectionsInput3D, [], |i, o| solver::imperfections::solve_with_imperfections_3d(i.solver, &i.imperfections));

fn staged_3d(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    analysis_text(p, out, t, &[], |json, _| {
        let input = solver::staged::parse_staged_3d(json)?;
        solver::staged::solve_staged_3d(&input)
    })
}

// ---------------------------------------------------------------------------------------------
// 2D analyses

analysis_fn!(linear_2d, ElasticInput2D, [], |i, o| solver::linear::solve_2d_typed(&i).map(|r| r.into_typed()));
analysis_fn!(multi_case_2d, solver::load_cases::MultiCaseInput, [], |i, o| solver::load_cases::solve_multi_case_2d(&i));
analysis_fn!(pdelta_2d, types::SolverInput, [MaxIter, Tolerance], |i, o| solver::pdelta::solve_pdelta_2d(&i, o.max_iter(), o.tolerance()));
analysis_fn!(buckling_2d, types::SolverInput, [NumModes], |i, o| solver::buckling::solve_buckling_2d(&i, o.num_modes()));
analysis_fn!(modal_2d, types::ModalInput, [NumModes], |i, o| solver::modal::solve_modal_2d(&i.solver, &i.densities, o.num_modes()));
analysis_fn!(spectral_2d, types::SpectralInput, [], |i, o| solver::spectral::solve_spectral_2d(&i));
analysis_fn!(time_history_2d, types::TimeHistoryInput, [], |i, o| solver::time_integration::solve_time_history_2d(&i));
analysis_fn!(moving_loads_2d, types::MovingLoadInput, [], |i, o| solver::moving_loads::solve_moving_loads_2d(&i));
analysis_fn!(plastic_2d, types::PlasticInput, [], |i, o| solver::plastic::solve_plastic_2d(&i));
analysis_fn!(corotational_2d, types::SolverInput, [MaxIter, Tolerance, NIncrements], |i, o| solver::corotational::solve_corotational_2d(
    &i, o.max_iter(), o.tolerance(), o.n_increments(), false));
analysis_fn!(nonlinear_material_2d, types::NonlinearMaterialInput, [], |i, o| solver::material_nonlinear::solve_nonlinear_material_2d(&i));
analysis_fn!(cable_2d, types::CableInput<types::SolverInput>, [MaxIter, Tolerance], |i, o| {
    solver::cable::solve_cable_2d_pretensioned(&i.solver, &i.densities, &i.pretension, o.max_iter(), o.tolerance()).map(|r| r.results)
});
analysis_fn!(kinematics_2d, types::SolverInput, [], |i, o| Ok::<_, String>(solver::kinematic::analyze_kinematics_2d(&i)));

#[derive(Deserialize)]
struct DiagramsInput2D {
    input: types::SolverInput,
    results: types::AnalysisResults,
}
analysis_fn!(diagrams_2d, DiagramsInput2D, [], |i, o| {
    for ef in &i.results.element_forces {
        postprocess::diagrams::validate_diagram_input_2d(ef)?;
    }
    postprocess::diagrams::try_compute_diagrams_2d(&i.input, &i.results)
});
analysis_fn!(combine_2d, postprocess::combinations::CombinationInput, [], |i, o| {
    postprocess::combinations::combine_results_checked(&i).map(|r| OrNull::from(r.map(|r| r.into_typed())))
});
analysis_fn!(envelope_2d, Vec<types::AnalysisResults>, [], |i, o| {
    if i.is_empty() { Ok(OrNull::Null(())) } else { postprocess::combinations::compute_envelope(&i).map(OrNull::Some) }
});
analysis_fn!(winkler_2d, solver::winkler::WinklerInput, [], |i, o| solver::winkler::solve_winkler_2d(&i));
analysis_fn!(ssi_2d, solver::ssi::SSIInput, [], |i, o| solver::ssi::solve_ssi_2d(&i));
analysis_fn!(influence_line_2d, postprocess::influence::InfluenceLineInput, [], |i, o| postprocess::influence::compute_influence_line(&i));

fn staged_2d(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    analysis_text(p, out, t, &[], |json, _| {
        let input = solver::staged::parse_staged_2d(json)?;
        solver::staged::solve_staged_2d(&input)
    })
}

// ---------------------------------------------------------------------------------------------
// Model review and sections

fn sanity_review(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    analysis_text(p, out, t, &[], |json, _| {
        let text = sanity::review_json(json)?;
        let value: serde_json::Value = serde_json::from_str(&text).map_err(|e| format!("Serialize error: {e}"))?;
        match result_sites::contain(&value) {
            result_sites::Outgoing::Refused(refusal) => Err(refusal),
            _ => Ok(value),
        }
    })
}

analysis_fn!(section_properties, section::SectionInput, [], |i, o| section::analyze_section(&i));

// ---------------------------------------------------------------------------------------------
// Host methods

fn no_params(params: Option<&RawValue>) -> Result<(), MethodError> {
    match params.map(|p| p.get().trim()) {
        None | Some("null") | Some("{}") => Ok(()),
        Some(_) => Err(invalid("this method takes no params")),
    }
}

fn engine_info(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    no_params(p)?;
    let build: serde_json::Value = serde_json::from_str(&dedaliano_engine::engine_build_info()).unwrap_or_default();
    let info = serde_json::json!({
        "protocol": PROTOCOL,
        "protocolVersion": PROTOCOL_VERSION,
        "hostVersion": HOST_VERSION,
        "engineVersion": build["engineVersion"],
        "engineCommit": build["engineCommit"],
        "units": { "length": "m", "force": "kN", "time": "s", "modulus": "MPa", "angle": "rad" },
        "methods": method_names(),
    });
    write_result(out, &info, t)
}

fn ping(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    no_params(p)?;
    write_result(out, &serde_json::json!({ "pong": true }), t)
}

fn shutdown(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    no_params(p)?;
    write_result(out, &serde_json::json!({ "stopping": true }), t)
}

// ---------------------------------------------------------------------------------------------
// Test hooks (only with KONSTRUI_ENGINE_TEST_HOOKS=1)

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct HookParams {
    #[serde(default)]
    ms: u64,
    #[serde(default)]
    bytes: usize,
    #[serde(default)]
    code: i32,
    #[serde(default)]
    text: String,
}

fn hook_params(p: Option<&RawValue>) -> Result<HookParams, MethodError> {
    match p {
        None => Ok(HookParams::default()),
        Some(raw) => serde_json::from_str(raw.get()).map_err(|e| invalid(format!("Invalid params: {e}"))),
    }
}

fn test_panic(p: Option<&RawValue>, _: &mut Vec<u8>, _: &mut Timings, _: &Config) -> Result<(), MethodError> {
    let h = hook_params(p)?;
    panic!("test.panic: {}", h.text);
}

fn test_abort(_: Option<&RawValue>, _: &mut Vec<u8>, _: &mut Timings, _: &Config) -> Result<(), MethodError> {
    std::process::abort();
}

fn test_exit(p: Option<&RawValue>, _: &mut Vec<u8>, _: &mut Timings, _: &Config) -> Result<(), MethodError> {
    std::process::exit(hook_params(p)?.code);
}

fn test_sleep(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    let h = hook_params(p)?;
    std::thread::sleep(std::time::Duration::from_millis(h.ms));
    write_result(out, &serde_json::json!({ "slept": h.ms }), t)
}

fn test_allocate(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    let h = hook_params(p)?;
    let mut v = vec![0u8; h.bytes];
    // Touch every page so the memory is really used.
    for i in (0..v.len()).step_by(4096) {
        v[i] = 1;
    }
    let touched = v.iter().step_by(4096).filter(|&&b| b == 1).count();
    drop(v);
    write_result(out, &serde_json::json!({ "allocated": h.bytes, "pages": touched }), t)
}

fn test_print(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    let h = hook_params(p)?;
    println!("{}", h.text);
    print!("{}", h.text);
    write_result(out, &serde_json::json!({ "printed": h.text.len() }), t)
}

fn test_echo(p: Option<&RawValue>, out: &mut Vec<u8>, t: &mut Timings, _: &Config) -> Result<(), MethodError> {
    let raw = p.map(|r| r.get()).unwrap_or("null");
    out.extend_from_slice(raw.as_bytes());
    let _ = t;
    Ok(())
}

static METHODS: &[Method] = &[
    Method { name: "engine.info", run: engine_info, test_only: false, shutdown: false },
    m("ping", ping),
    Method { name: "shutdown", run: shutdown, test_only: false, shutdown: true },
    // 3D
    m("linear3d", linear_3d),
    m("multiCase3d", multi_case_3d),
    m("pdelta3d", pdelta_3d),
    m("buckling3d", buckling_3d),
    m("modal3d", modal_3d),
    m("spectral3d", spectral_3d),
    m("timeHistory3d", time_history_3d),
    m("movingLoads3d", moving_loads_3d),
    m("plastic3d", plastic_3d),
    m("corotational3d", corotational_3d),
    m("nonlinearMaterial3d", nonlinear_material_3d),
    m("staged3d", staged_3d),
    m("cable3d", cable_3d),
    m("kinematics3d", kinematics_3d),
    m("diagrams3d", diagrams_3d),
    m("combine3d", combine_3d),
    m("envelope3d", envelope_3d),
    m("winkler3d", winkler_3d),
    m("ssi3d", ssi_3d),
    m("influenceLine3d", influence_line_3d),
    m("influenceMatrix3d", influence_matrix_3d),
    m("constrained3d", constrained_3d),
    m("contact3d", contact_3d),
    m("harmonic3d", harmonic_3d),
    m("imperfections3d", imperfections_3d),
    m("fiberNonlinear3d", fiber_nonlinear_3d),
    m("creepShrinkage3d", creep_shrinkage_3d),
    // 2D
    m("linear2d", linear_2d),
    m("multiCase2d", multi_case_2d),
    m("pdelta2d", pdelta_2d),
    m("buckling2d", buckling_2d),
    m("modal2d", modal_2d),
    m("spectral2d", spectral_2d),
    m("timeHistory2d", time_history_2d),
    m("movingLoads2d", moving_loads_2d),
    m("plastic2d", plastic_2d),
    m("corotational2d", corotational_2d),
    m("nonlinearMaterial2d", nonlinear_material_2d),
    m("staged2d", staged_2d),
    m("cable2d", cable_2d),
    m("kinematics2d", kinematics_2d),
    m("diagrams2d", diagrams_2d),
    m("combine2d", combine_2d),
    m("envelope2d", envelope_2d),
    m("winkler2d", winkler_2d),
    m("ssi2d", ssi_2d),
    m("influenceLine2d", influence_line_2d),
    // Review and sections
    m("sanityReview", sanity_review),
    m("sectionProperties", section_properties),
    // Test hooks
    t("test.panic", test_panic),
    t("test.abort", test_abort),
    t("test.exit", test_exit),
    t("test.sleep", test_sleep),
    t("test.allocate", test_allocate),
    t("test.print", test_print),
    t("test.echo", test_echo),
];
