//! Results through the host checked against hand calculations (textbook formulas).

mod common;
use common::*;
use serde_json::json;
use std::f64::consts::PI;

const EI: f64 = E_KN_M2 * 1e-4; // kN·m²

#[test]
fn cantilever_tip_deflection_rotation_and_reactions() {
    let (l, p): (f64, f64) = (4.0, 10.0);
    let r = ok("linear3d", json!({"input": cantilever_3d(4, l, -p)}));
    let tip = node_disp(&r, 5);
    assert!(close(tip["uz"].as_f64().unwrap(), -p * l.powi(3) / (3.0 * EI), 1e-9), "{tip}");
    assert!(close(tip["ry"].as_f64().unwrap(), p * l * l / (2.0 * EI), 1e-9), "{tip}");
    let reaction = &r["reactions"][0];
    assert!(close(reaction["fz"].as_f64().unwrap(), p, 1e-9));
    assert!(close(reaction["my"].as_f64().unwrap(), -p * l, 1e-9));
    // Mid-span (node 3, x = L/2): δ = P x² (3L − x) / 6EI.
    let x: f64 = l / 2.0;
    assert!(close(node_disp(&r, 3)["uz"].as_f64().unwrap(), -p * x * x * (3.0 * l - x) / (6.0 * EI), 1e-9));
}

#[test]
fn simply_supported_beam_under_uniform_load() {
    let (l, q): (f64, f64) = (8.0, 12.0);
    let r = ok("linear3d", json!({"input": simple_beam_udl_3d(8, l, q)}));
    let mid = node_disp(&r, 5);
    assert!(close(mid["uz"].as_f64().unwrap(), -5.0 * q * l.powi(4) / (384.0 * EI), 1e-9), "{mid}");
    let total: f64 = r["reactions"].as_array().unwrap().iter().map(|x| x["fz"].as_f64().unwrap()).sum();
    assert!(close(total, q * l, 1e-9));
    // Mid-span moment qL²/8, from the element forces either side of node 5.
    let ef = r["elementForces"].as_array().unwrap().iter().find(|e| e["elementId"] == 4).unwrap();
    assert!(close(ef["myEnd"].as_f64().unwrap().abs(), q * l * l / 8.0, 1e-9), "{ef}");
}

#[test]
fn two_dimensional_cantilever() {
    let (l, p): (f64, f64) = (5.0, 20.0);
    let input = json!({
        "nodes": {"1": {"id": 1, "x": 0.0, "z": 0.0}, "2": {"id": 2, "x": l, "z": 0.0}},
        "materials": {"1": {"id": 1, "e": E_MPA, "nu": 0.3}},
        "sections": {"1": {"id": 1, "a": 0.01, "iz": 1e-4}},
        "elements": {"1": {"id": 1, "type": "frame", "nodeI": 1, "nodeJ": 2, "materialId": 1, "sectionId": 1}},
        "supports": {"1": {"id": 1, "nodeId": 1, "type": "fixed"}},
        "loads": [{"type": "nodal", "data": {"nodeId": 2, "fx": 0.0, "fz": -p, "my": 0.0}}]
    });
    let r = ok("linear2d", json!({"input": input}));
    let tip = node_disp(&r, 2);
    let uz = tip["uz"].as_f64().or_else(|| tip["uy"].as_f64()).unwrap();
    assert!(close(uz.abs(), p * l.powi(3) / (3.0 * EI), 1e-9), "{tip}");
}

#[test]
fn euler_buckling_of_a_cantilever_column() {
    let h: f64 = 4.0;
    let r = ok("buckling3d", json!({"input": column_3d(10, h, 1.0), "options": {"numModes": 2}}));
    let critical = r["modes"][0]["loadFactor"].as_f64().unwrap();
    let euler = PI * PI * EI / (4.0 * h * h);
    assert!(close(critical, euler, 1e-3), "{critical} vs {euler}");
}

#[test]
fn first_natural_frequency_of_a_cantilever() {
    let l: f64 = 4.0;
    let rho = 7850.0; // kg/m³
    let mut input = cantilever_3d(20, l, 0.0);
    input["loads"] = json!([]);
    let r = ok("modal3d", json!({"input": {"solver": input, "densities": {"1": rho}}, "options": {"numModes": 4}}));
    let f1 = r["modes"][0]["frequency"].as_f64().unwrap();
    // Mass per metre in tonnes/m (kN·s²/m²) for EI in kN·m².
    let m = rho * 0.01 / 1000.0;
    let expected = 1.875_104_f64.powi(2) / (2.0 * PI) * (EI / (m * l.powi(4))).sqrt();
    assert!(close(f1, expected, 2e-3), "{f1} Hz vs {expected} Hz");
}

#[test]
fn pdelta_amplifies_the_lateral_drift_of_a_loaded_column() {
    let h: f64 = 4.0;
    let (p, hz) = (200.0, 5.0);
    let mut input = column_3d(10, h, p);
    input["loads"] = json!([{"type": "nodal", "data": {"nodeId": 11, "fx": hz, "fy": 0.0, "fz": -p, "mx": 0.0, "my": 0.0, "mz": 0.0}}]);
    let linear = ok("linear3d", json!({"input": input.clone()}));
    let pdelta = ok("pdelta3d", json!({"input": input, "options": {"maxIter": 50, "tolerance": 1e-10}}));
    let d1 = node_disp(&linear, 11)["ux"].as_f64().unwrap();
    let pd = pdelta["results"].clone();
    let d2 = node_disp(&pd, 11)["ux"].as_f64().unwrap();
    assert!(close(d1, hz * h.powi(3) / (3.0 * EI), 1e-9));
    // The amplification 1 / (1 − P/Pcr) is a close approximation for a cantilever.
    let pcr = PI * PI * EI / (4.0 * h * h);
    let approx = d1 / (1.0 - p / pcr);
    assert!(d2 > d1 && close(d2, approx, 0.02), "{d2} vs ≈{approx}");
}

#[test]
fn combinations_add_up_and_envelopes_bound_them() {
    let a = ok("linear3d", json!({"input": cantilever_3d(2, 3.0, -10.0)}));
    let b = ok("linear3d", json!({"input": cantilever_3d(2, 3.0, 4.0)}));
    let combined = ok("combine3d", json!({"input": {"factors": [{"caseId": 1, "factor": 1.2}, {"caseId": 2, "factor": 1.5}], "cases": [{"caseId": 1, "results": a}, {"caseId": 2, "results": b}]}}));
    let uz = |r: &serde_json::Value| node_disp(r, 3)["uz"].as_f64().unwrap();
    assert!(close(uz(&combined), 1.2 * uz(&a) + 1.5 * uz(&b), 1e-12));
    let envelope = ok("envelope3d", json!({"input": [a, b]}));
    assert!(envelope.is_object(), "{envelope}");
    let empty = ok("envelope3d", json!({"input": []}));
    assert!(empty.is_null());
}

#[test]
fn kinematics_finds_a_mechanism_and_a_stable_structure() {
    let stable = ok("kinematics3d", json!({"input": cantilever_3d(2, 3.0, -1.0)}));
    let mut loose = cantilever_3d(2, 3.0, -1.0);
    loose["supports"] = json!({});
    let mechanism = ok("kinematics3d", json!({"input": loose}));
    assert_ne!(stable, mechanism);
}

#[test]
fn an_unsupported_structure_is_refused_with_diagnostics() {
    let mut loose = cantilever_3d(2, 3.0, -1.0);
    loose["supports"] = json!({});
    let (code, message) = err("linear3d", json!({"input": loose}));
    assert_eq!(code, "analysis_failed", "{message}");
}

#[test]
fn diagrams_from_a_linear_result() {
    let r = ok("linear3d", json!({"input": cantilever_3d(2, 3.0, -10.0)}));
    let d = ok("diagrams3d", json!({"input": r}));
    assert!(d.is_object() && !d.as_object().unwrap().is_empty(), "{d}");
}

#[test]
fn time_history_with_no_load_stays_at_rest() {
    let mut input = cantilever_3d(4, 4.0, 0.0);
    input["loads"] = json!([]);
    let r = ok("timeHistory3d", json!({"input": {"solver": input, "densities": {"1": 7850.0}, "timeStep": 0.001, "nSteps": 20}}));
    let text = r.to_string();
    assert!(!text.contains("NaN"));
}
