//! The wire contract: envelopes, versions, ids, options and every way a request can be wrong.

mod common;
use common::*;
use konstrui_engine_host::method_names;
use serde_json::{json, Value};

fn body(text: &str) -> Value {
    let b = raw_call(text.as_bytes());
    let v: Value = serde_json::from_slice(&b).expect("response is JSON");
    check_envelope(&v);
    v
}

#[test]
fn engine_info_reports_protocol_units_and_methods() {
    let info = ok("engine.info", Value::Null);
    assert_eq!(info["protocol"], "konstrui.engine");
    assert_eq!(info["protocolVersion"], 1);
    assert_eq!(info["units"]["force"], "kN");
    assert_eq!(info["units"]["modulus"], "MPa");
    let methods: Vec<String> = serde_json::from_value(info["methods"].clone()).unwrap();
    assert_eq!(methods.len(), method_names().len());
    assert!(methods.iter().all(|m| !m.starts_with("test.")), "test hooks must not be listed");
    assert!(info["engineVersion"].as_str().is_some());
}

#[test]
fn ids_are_echoed_including_the_largest() {
    for id in [0u64, 1, 42, u32::MAX as u64 + 1, u64::MAX] {
        let r = call(&json!({"v": 1, "id": id, "method": "ping"}));
        assert_eq!(r["id"].as_u64(), Some(id));
    }
}

#[test]
fn params_may_be_absent_null_or_empty_for_host_methods() {
    for p in ["", ",\"params\":null", ",\"params\":{}"] {
        let r = body(&format!("{{\"v\":1,\"id\":3,\"method\":\"ping\"{p}}}"));
        assert_eq!(r["ok"], true, "{p}: {r}");
    }
    let r = body("{\"v\":1,\"id\":3,\"method\":\"ping\",\"params\":{\"x\":1}}");
    assert_eq!(r["error"]["code"], "invalid_input");
}

#[test]
fn bad_envelopes_are_bad_requests() {
    let cases = [
        "",
        " ",
        "null",
        "[]",
        "42",
        "\"ping\"",
        "{",
        "{}",
        "{\"v\":1}",
        "{\"v\":1,\"id\":1}",
        "{\"v\":1,\"method\":\"ping\"}",
        "{\"id\":1,\"method\":\"ping\"}",
        "{\"v\":\"1\",\"id\":1,\"method\":\"ping\"}",
        "{\"v\":1,\"id\":-1,\"method\":\"ping\"}",
        "{\"v\":1,\"id\":1.5,\"method\":\"ping\"}",
        "{\"v\":1,\"id\":\"1\",\"method\":\"ping\"}",
        "{\"v\":1,\"id\":1,\"method\":7}",
        "{\"v\":1,\"id\":1,\"method\":\"ping\",\"extra\":true}",
        "{\"v\":1,\"id\":1,\"method\":\"ping\",\"method\":\"ping\"}",
        "{\"v\":1,\"id\":1,\"method\":\"ping\"} trailing",
        "{\"v\":1,\"id\":1,\"method\":\"ping\"}{}",
        "{\"v\":1,\"id\":18446744073709551616,\"method\":\"ping\"}",
    ];
    for c in cases {
        let r = body(c);
        assert_eq!(r["error"]["code"], "bad_request", "{c:?}: {r}");
    }
}

#[test]
fn the_id_of_a_broken_envelope_is_kept_when_it_can_be_read() {
    let r = body("{\"v\":1,\"id\":77,\"method\":\"ping\",\"bogus\":1}");
    assert_eq!(r["id"], 77);
    let r = body("not json");
    assert!(r["id"].is_null());
}

#[test]
fn invalid_utf8_and_binary_are_refused() {
    let r = raw_call(b"{\"v\":1,\"id\":1,\"method\":\"p\xffng\"}");
    let v: Value = serde_json::from_slice(&r).unwrap();
    assert_eq!(v["error"]["code"], "bad_request");
    let r = raw_call(&[0u8, 159, 146, 150, 255, 0, 1]);
    let v: Value = serde_json::from_slice(&r).unwrap();
    assert_eq!(v["error"]["code"], "bad_request");
}

#[test]
fn escaped_method_names_still_resolve() {
    let r = body("{\"v\":1,\"id\":1,\"method\":\"p\\u0069ng\"}");
    assert_eq!(r["ok"], true, "{r}");
}

#[test]
fn other_versions_are_refused() {
    for v in [0, 2, 99, u32::MAX] {
        let r = call(&json!({"v": v, "id": 5, "method": "ping"}));
        assert_eq!(r["error"]["code"], "unsupported_version");
        assert_eq!(r["id"], 5);
    }
}

#[test]
fn unknown_methods_and_hidden_test_hooks() {
    for name in ["", "Linear3d", "linear3D", "linear", "test.nothing", " ping"] {
        let r = call(&request(1, name, Value::Null));
        assert_eq!(r["error"]["code"], "unknown_method", "{name}");
    }
    // Without the switch the test hooks do not exist.
    let mut out = Vec::new();
    konstrui_engine_host::handle(br#"{"v":1,"id":1,"method":"test.panic"}"#, &mut out, &konstrui_engine_host::Config::default());
    let v: Value = serde_json::from_slice(&out[4..]).unwrap();
    assert_eq!(v["error"]["code"], "unknown_method");
}

#[test]
fn every_analysis_method_routes_to_its_own_input_type() {
    for name in method_names() {
        if ["engine.info", "ping", "shutdown"].contains(&name) {
            continue;
        }
        // No params at all.
        let (code, msg) = err(name, Value::Null);
        assert_eq!(code, "invalid_input", "{name}: {msg}");
        // Params without input.
        let (code, msg) = err(name, json!({}));
        assert_eq!(code, "invalid_input", "{name}: {msg}");
        assert!(msg.contains("input"), "{name}: {msg}");
        // An empty input: refused as input (or by the engine for the ones that read the text
        // themselves), never a panic.
        let (code, msg) = err(name, json!({"input": {}}));
        assert!(code == "invalid_input" || code == "analysis_failed", "{name}: {code} {msg}");
        // Unknown keys next to input.
        let (code, msg) = err(name, json!({"input": {}, "opts": {}}));
        assert_eq!(code, "invalid_input", "{name}: {msg}");
    }
}

#[test]
fn options_are_checked_per_method() {
    let model = cantilever_3d(2, 3.0, -1.0);
    let (_, m) = err("linear3d", json!({"input": model, "options": {"numModes": 3}}));
    assert!(m.contains("numModes is not used"), "{m}");
    let (_, m) = err("buckling3d", json!({"input": model}));
    assert!(m.contains("numModes is required"), "{m}");
    let (_, m) = err("buckling3d", json!({"input": model, "options": {"numModes": 0}}));
    assert!(m.contains("at least 1"), "{m}");
    let (_, m) = err("pdelta3d", json!({"input": model, "options": {"maxIter": 10}}));
    assert!(m.contains("tolerance is required"), "{m}");
    for bad in [json!(0.0), json!(-1e-6), json!("1e-6"), json!(null)] {
        let (code, m) = err("pdelta3d", json!({"input": model, "options": {"maxIter": 10, "tolerance": bad}}));
        assert_eq!(code, "invalid_input", "{bad}: {m}");
    }
    let (_, m) = err("buckling3d", json!({"input": model, "options": {"numModes": 2, "numMode": 2}}));
    assert!(m.contains("numMode"), "{m}");
    let (_, m) = err("buckling3d", json!({"input": model, "options": {"numModes": 1001}}));
    assert!(m.contains("at most 1000"), "{m}");
    let (_, m) = err("corotational3d", json!({"input": model, "options": {"maxIter": 5, "tolerance": 1e-6, "nIncrements": u64::MAX}}));
    assert!(m.contains("at most 10000"), "{m}");
    let (_, m) = err("pdelta3d", json!({"input": model, "options": {"maxIter": 10_001, "tolerance": 1e-6}}));
    assert!(m.contains("at most 10000"), "{m}");
    let (_, m) = err("buckling3d", json!({"input": model, "options": {"numModes": -2}}));
    assert!(m.contains("Invalid params"), "{m}");
    let (_, m) = err("buckling3d", json!({"input": model, "options": {"numModes": 2.5}}));
    assert!(m.contains("Invalid params"), "{m}");
}

#[test]
fn model_errors_say_where_they_are() {
    let mut model = cantilever_3d(2, 3.0, -1.0);
    model["sections"]["1"]["iy"] = json!("big");
    let (code, m) = err("linear3d", json!({"input": model}));
    assert_eq!(code, "invalid_input");
    assert!(m.contains("line") && m.contains("column"), "{m}");

    let mut model = cantilever_3d(2, 3.0, -1.0);
    model["elements"]["1"]["nodeJ"] = json!(99);
    let (code, m) = err("linear3d", json!({"input": model}));
    assert!(code == "invalid_input" || code == "analysis_failed", "{code} {m}");

    let mut model = cantilever_3d(2, 3.0, -1.0);
    model.as_object_mut().unwrap().remove("nodes");
    let (code, m) = err("linear3d", json!({"input": model}));
    assert_eq!(code, "invalid_input");
    assert!(m.contains("nodes"), "{m}");
}

#[test]
fn numbers_json_cannot_carry_are_refused() {
    let model = serde_json::to_string(&cantilever_3d(2, 3.0, -1.0)).unwrap();
    for (bad, with) in [("\"a\":0.01", "\"a\":NaN"), ("\"a\":0.01", "\"a\":Infinity"), ("\"a\":0.01", "\"a\":1e999"), ("\"a\":0.01", "\"a\":-0.0e-0")] {
        let text = model.replacen(bad, with, 1);
        let r = body(&format!("{{\"v\":1,\"id\":1,\"method\":\"linear3d\",\"params\":{{\"input\":{text}}}}}"));
        assert_eq!(r["ok"], false, "{with}: {r}");
        let code = r["error"]["code"].as_str().unwrap();
        if with.contains("-0.0") {
            // −0 is a number; the engine refuses a zero area itself.
            assert!(code == "invalid_input" || code == "analysis_failed", "{with}: {r}");
        } else {
            // NaN and Infinity are not JSON, so the whole request is unreadable.
            assert!(code == "bad_request" || code == "invalid_input", "{with}: {r}");
        }
    }
}

#[test]
fn deeply_nested_input_is_refused_not_a_stack_overflow() {
    let depth = 100_000;
    let text = format!("{{\"v\":1,\"id\":1,\"method\":\"linear3d\",\"params\":{{\"input\":{}{}}}}}", "[".repeat(depth), "]".repeat(depth));
    let r = body(&text);
    // Either the envelope parse or the model parse refuses it; what matters is an answer.
    let code = r["error"]["code"].as_str().unwrap();
    assert!(code == "bad_request" || code == "invalid_input", "{r}");
    // The same depth inside an object the engine reads recursively.
    let text = format!("{{\"v\":1,\"id\":1,\"method\":\"linear3d\",\"params\":{{\"input\":{{\"nodes\":{}0{}}}}}}}", "{\"a\":".repeat(depth), "}".repeat(depth));
    let r = body(&text);
    assert_eq!(r["ok"], false, "{r}");
}

#[test]
fn duplicate_ids_in_a_model_are_refused() {
    let model = serde_json::to_string(&cantilever_3d(1, 3.0, -1.0)).unwrap();
    let dup = model.replacen("\"nodes\":{", "\"nodes\":{\"1\":{\"id\":1,\"x\":9.0,\"y\":0.0,\"z\":0.0},", 1);
    let r = body(&format!("{{\"v\":1,\"id\":1,\"method\":\"linear3d\",\"params\":{{\"input\":{dup}}}}}"));
    assert_eq!(r["ok"], false, "{r}");
}

#[test]
fn a_panic_is_answered_and_the_next_request_works() {
    for i in 0..50 {
        let (code, m) = err("test.panic", json!({"text": format!("number {i}")}));
        assert_eq!(code, "internal_panic");
        assert!(m.contains(&format!("number {i}")) && m.contains("methods.rs"), "{m}");
        assert_eq!(ok("ping", Value::Null)["pong"], true);
    }
}

#[test]
fn large_echo_round_trips_exactly() {
    let big = "x".repeat(20 << 20);
    let r = ok("test.echo", json!({"text": big}));
    assert_eq!(r["text"].as_str().unwrap().len(), 20 << 20);
}

#[test]
fn errors_carry_engine_diagnostics_as_details() {
    let mut model = cantilever_3d(2, 3.0, -1.0);
    model["supports"] = json!({});
    let r = call(&request(1, "linear3d", json!({"input": model})));
    assert_eq!(r["error"]["code"], "analysis_failed");
    if let Some(d) = r["error"].get("details") {
        assert!(d.is_object(), "{d}");
    }
}

#[test]
fn stats_report_memory_on_linux() {
    let r = call(&request(1, "ping", Value::Null));
    if cfg!(target_os = "linux") {
        let rss = r["stats"]["rssBytes"].as_u64().unwrap();
        let peak = r["stats"]["peakRssBytes"].as_u64().unwrap();
        assert!(rss > 0 && peak >= rss, "{r}");
    }
}
