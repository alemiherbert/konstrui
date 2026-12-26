//! The host must answer exactly what the engine answers when called directly: the same bytes for a
//! result, and a refusal whenever the engine refuses. Models come from the engine's own random
//! model generators, so thousands of shapes are tried, not a handful.

mod common;
#[path = "../../engine/tests/fuzz_models/mod.rs"]
mod fuzz_models;

use common::*;
use dedaliano_engine as engine;
use proptest::prelude::*;
use serde_json::{json, Value};
use std::panic::{catch_unwind, AssertUnwindSafe};

/// The raw bytes of `result` in a successful response, or the error code.
fn host(method: &str, params: &str) -> Result<String, String> {
    let req = format!("{{\"v\":1,\"id\":9,\"method\":\"{method}\",\"params\":{params}}}");
    let body = String::from_utf8(raw_call(req.as_bytes())).unwrap();
    let head = "{\"v\":1,\"id\":9,\"ok\":true,\"result\":";
    if let Some(rest) = body.strip_prefix(head) {
        let end = rest.rfind(",\"stats\":").expect("stats after result");
        Ok(rest[..end].to_string())
    } else {
        let v: Value = serde_json::from_str(&body).unwrap();
        assert_eq!(v["ok"], false, "{body}");
        Err(v["error"]["code"].as_str().unwrap().to_string())
    }
}

/// Runs the engine's solver directly, the way its own wasm wrappers do (parse, solve,
/// `boundary::to_json`). The wrappers themselves can't be called off wasm: their error path builds
/// a JS value, which aborts natively. A panic in the solver counts as the engine refusing.
fn direct(f: impl FnOnce() -> Option<String>) -> Option<String> {
    catch_unwind(AssertUnwindSafe(f)).ok().flatten()
}

fn out<T: serde::Serialize>(r: Result<T, String>) -> Option<String> {
    engine::boundary::to_json(&r.ok()?).ok()
}

fn agree(method: &str, params: String, expected: Option<String>) -> Result<(), TestCaseError> {
    let got = host(method, &params);
    match (expected, got) {
        (Some(e), Ok(g)) => {
            // The engine reports its own wall-clock timings inside results; those differ run to
            // run. Everything else must match byte for byte.
            let (e, g) = (without_timings(&e), without_timings(&g));
            let at = e.bytes().zip(g.bytes()).position(|(a, b)| a != b).unwrap_or(e.len().min(g.len()));
            let from = at.saturating_sub(120);
            prop_assert!(e == g, "{method}: host bytes differ from the engine's at byte {at} (lengths {} and {})\nengine: …{}\nhost:   …{}", e.len(), g.len(), &e[from..(at + 120).min(e.len())], &g[from..(at + 120).min(g.len())]);
        }
        (None, Err(code)) => prop_assert!(code == "invalid_input" || code == "analysis_failed", "{method}: unexpected code {code}"),
        (Some(_), Err(code)) => prop_assert!(false, "{method}: engine solved it but the host refused with {code}"),
        (None, Ok(_)) => prop_assert!(false, "{method}: engine refused but the host answered"),
    }
    Ok(())
}

fn without_timings(text: &str) -> String {
    fn strip(v: &mut Value) {
        match v {
            Value::Object(m) => {
                if let Some(Value::Object(t)) = m.get_mut("timings") {
                    for x in t.values_mut() {
                        if x.is_number() {
                            *x = json!(0);
                        }
                    }
                }
                m.values_mut().for_each(strip);
            }
            Value::Array(a) => a.iter_mut().for_each(strip),
            _ => {}
        }
    }
    let mut v: Value = serde_json::from_str(text).unwrap();
    strip(&mut v);
    serde_json::to_string(&v).unwrap()
}

fn model_3d(seed: u64) -> String {
    serde_json::to_string(&fuzz_models::random_3d_model(seed)).unwrap()
}

fn model_2d(seed: u64) -> String {
    serde_json::to_string(&fuzz_models::random_2d_model(seed)).unwrap()
}

fn parse3(json: &str) -> Option<engine::types::SolverInput3D> {
    serde_json::from_str::<engine::types::units::ElasticInput3D>(json).ok().map(|i| i.into_legacy())
}

proptest! {
    #![proptest_config(ProptestConfig { cases: 400, failure_persistence: None, ..ProptestConfig::default() })]

    #[test]
    fn linear_3d(seed in any::<u64>()) {
        let m = model_3d(seed);
        let e = direct(|| {
            let r = engine::solver::linear::solve_3d(&parse3(&m)?).ok()?;
            engine::boundary::to_json(&r.into_typed()).ok()
        });
        agree("linear3d", format!("{{\"input\":{m}}}"), e)?;
    }

    #[test]
    fn linear_2d(seed in any::<u64>()) {
        let m = model_2d(seed);
        let e = direct(|| {
            let i: engine::types::units::ElasticInput2D = serde_json::from_str(&m).ok()?;
            let r = engine::solver::linear::solve_2d_typed(&i).ok()?;
            engine::boundary::to_json(&r.into_typed()).ok()
        });
        agree("linear2d", format!("{{\"input\":{m}}}"), e)?;
    }

    #[test]
    fn kinematics_3d(seed in any::<u64>()) {
        let m = model_3d(seed);
        let e = direct(|| engine::boundary::to_json(&engine::solver::kinematic::analyze_kinematics_3d(&parse3(&m)?)).ok());
        agree("kinematics3d", format!("{{\"input\":{m}}}"), e)?;
    }
}

proptest! {
    #![proptest_config(ProptestConfig { cases: 120, failure_persistence: None, ..ProptestConfig::default() })]

    #[test]
    fn pdelta_3d(seed in any::<u64>(), max_iter in 1usize..30, tol_exp in 2i32..10) {
        let m = model_3d(seed);
        let tol = 10f64.powi(-tol_exp);
        let e = direct(|| out(engine::solver::pdelta::solve_pdelta_3d(&parse3(&m)?, max_iter, tol)));
        agree("pdelta3d", format!("{{\"input\":{m},\"options\":{{\"maxIter\":{max_iter},\"tolerance\":{}}}}}", json!(tol)), e)?;
    }

    #[test]
    fn buckling_3d(seed in any::<u64>(), modes in 1usize..6) {
        let m = model_3d(seed);
        let e = direct(|| out(engine::solver::buckling::solve_buckling_3d(&parse3(&m)?, modes)));
        agree("buckling3d", format!("{{\"input\":{m},\"options\":{{\"numModes\":{modes}}}}}"), e)?;
    }

    #[test]
    fn modal_3d(seed in any::<u64>(), modes in 1usize..6) {
        let (model, densities) = fuzz_models::random_3d_model_rich(seed);
        let input = serde_json::to_string(&json!({"solver": model, "densities": densities})).unwrap();
        let e = direct(|| {
            let i: engine::types::ModalInput3D = serde_json::from_str(&input).ok()?;
            out(engine::solver::modal::solve_modal_3d(&i.solver, &i.densities, modes))
        });
        agree("modal3d", format!("{{\"input\":{input},\"options\":{{\"numModes\":{modes}}}}}"), e)?;
    }

    #[test]
    fn corotational_3d(seed in any::<u64>(), inc in 1usize..5) {
        let m = model_3d(seed);
        let e = direct(|| out(engine::solver::corotational::solve_corotational_3d(&parse3(&m)?, 20, 1e-6, inc, false)));
        agree("corotational3d", format!("{{\"input\":{m},\"options\":{{\"maxIter\":20,\"tolerance\":1e-6,\"nIncrements\":{inc}}}}}"), e)?;
    }
}

/// The rich generators exercise every element and load kind the assemblers branch on.
#[test]
fn rich_models_match_for_linear_3d_and_2d() {
    for seed in 0..300u64 {
        let (m, _) = fuzz_models::random_3d_model_rich(seed);
        let text = serde_json::to_string(&m).unwrap();
        let e = direct(|| {
            let r = engine::solver::linear::solve_3d(&parse3(&text)?).ok()?;
            engine::boundary::to_json(&r.into_typed()).ok()
        });
        agree("linear3d", format!("{{\"input\":{text}}}"), e).unwrap();

        let (m, _) = fuzz_models::random_2d_model_rich(seed);
        let text = serde_json::to_string(&m).unwrap();
        let e = direct(|| {
            let i: engine::types::units::ElasticInput2D = serde_json::from_str(&text).ok()?;
            let r = engine::solver::linear::solve_2d_typed(&i).ok()?;
            engine::boundary::to_json(&r.into_typed()).ok()
        });
        agree("linear2d", format!("{{\"input\":{text}}}"), e).unwrap();
    }
}

/// The same request twice gives the same bytes: no state leaks between requests.
#[test]
fn answers_do_not_depend_on_earlier_requests() {
    let a = host("linear3d", &format!("{{\"input\":{}}}", model_3d(7)));
    for s in 0..50 {
        let _ = host("linear3d", &format!("{{\"input\":{}}}", model_3d(s)));
        let _ = host("test.panic", "{\"text\":\"between\"}");
    }
    assert_eq!(a, host("linear3d", &format!("{{\"input\":{}}}", model_3d(7))));
}
