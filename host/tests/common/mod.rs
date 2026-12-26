//! Shared helpers for the host's tests: calling the host in process, and small models with
//! answers known from hand calculation.
#![allow(dead_code)]

use konstrui_engine_host::{handle, Config};
use serde_json::{json, Value};

pub fn config() -> Config {
    static HOOK: std::sync::Once = std::sync::Once::new();
    HOOK.call_once(konstrui_engine_host::install_panic_hook);
    Config { test_hooks: true }
}

/// Sends one request body through `handle` and returns the response frame's body (checking the
/// length prefix on the way).
pub fn raw_call(body: &[u8]) -> Vec<u8> {
    let mut out = Vec::new();
    handle(body, &mut out, &config());
    assert!(out.len() >= 4, "response frame without a length prefix");
    let len = u32::from_le_bytes(out[..4].try_into().unwrap()) as usize;
    assert_eq!(len, out.len() - 4, "length prefix does not match the body");
    out.split_off(4)
}

/// Sends a request and parses the response, checking the envelope's shape.
pub fn call(request: &Value) -> Value {
    let body = raw_call(&serde_json::to_vec(request).unwrap());
    let v: Value = serde_json::from_slice(&body).unwrap_or_else(|e| panic!("response is not JSON ({e}): {}", String::from_utf8_lossy(&body)));
    check_envelope(&v);
    v
}

/// Every response: `v` 1, an `id`, `ok`, and exactly one of `result` / `error`.
pub fn check_envelope(v: &Value) {
    assert_eq!(v["v"], 1, "{v}");
    assert!(v.get("id").is_some(), "no id: {v}");
    let ok = v["ok"].as_bool().unwrap_or_else(|| panic!("no ok flag: {v}"));
    if ok {
        assert!(v.get("result").is_some() && v.get("error").is_none(), "{v}");
        let stats = &v["stats"];
        for k in ["parseMs", "solveMs", "writeMs"] {
            assert!(stats[k].as_f64().is_some_and(|x| x >= 0.0), "stats.{k}: {v}");
        }
    } else {
        assert!(v.get("result").is_none(), "{v}");
        let code = v["error"]["code"].as_str().unwrap_or_else(|| panic!("no error code: {v}"));
        assert!(
            ["bad_request", "unsupported_version", "unknown_method", "invalid_input", "analysis_failed", "internal_panic", "frame_too_large"]
                .contains(&code),
            "unknown error code {code}"
        );
        assert!(v["error"]["message"].as_str().is_some_and(|m| !m.is_empty()), "{v}");
    }
}

pub fn request(id: u64, method: &str, params: Value) -> Value {
    json!({ "v": 1, "id": id, "method": method, "params": params })
}

pub fn ok(method: &str, params: Value) -> Value {
    let r = call(&request(7, method, params));
    assert_eq!(r["ok"], true, "{method} failed: {}", r["error"]);
    assert_eq!(r["id"], 7);
    r["result"].clone()
}

pub fn err(method: &str, params: Value) -> (String, String) {
    let r = call(&request(9, method, params));
    assert_eq!(r["ok"], false, "{method} should have failed: {r}");
    (r["error"]["code"].as_str().unwrap().to_string(), r["error"]["message"].as_str().unwrap().to_string())
}

pub const E_MPA: f64 = 200_000.0;
pub const E_KN_M2: f64 = 200e6;

pub fn fixed(node: usize) -> Value {
    json!({"nodeId": node, "rx": true, "ry": true, "rz": true, "rrx": true, "rry": true, "rrz": true})
}

/// A 3D cantilever along x, `n` frame elements over `length`, fixed at x = 0, with a load `fz`
/// at the tip. Section: A 0.01 m², Iy = Iz 1e-4 m⁴, J 1e-5 m⁴; E 200 GPa.
pub fn cantilever_3d(n: usize, length: f64, fz: f64) -> Value {
    let mut nodes = serde_json::Map::new();
    let mut elements = serde_json::Map::new();
    for i in 0..=n {
        nodes.insert((i + 1).to_string(), json!({"id": i + 1, "x": length * i as f64 / n as f64, "y": 0.0, "z": 0.0}));
    }
    for i in 1..=n {
        elements.insert(i.to_string(), json!({"id": i, "type": "frame", "nodeI": i, "nodeJ": i + 1, "materialId": 1, "sectionId": 1}));
    }
    json!({
        "nodes": nodes,
        "materials": {"1": {"id": 1, "e": E_MPA, "nu": 0.3}},
        "sections": {"1": {"id": 1, "a": 0.01, "iy": 1e-4, "iz": 1e-4, "j": 1e-5}},
        "elements": elements,
        "supports": {"1": fixed(1)},
        "loads": [{"type": "nodal", "data": {"nodeId": n + 1, "fx": 0.0, "fy": 0.0, "fz": fz, "mx": 0.0, "my": 0.0, "mz": 0.0}}]
    })
}

/// A 3D cantilever column along z (fixed at the base) with an axial load `-p` at the top.
pub fn column_3d(n: usize, height: f64, p: f64) -> Value {
    let mut nodes = serde_json::Map::new();
    let mut elements = serde_json::Map::new();
    for i in 0..=n {
        nodes.insert((i + 1).to_string(), json!({"id": i + 1, "x": 0.0, "y": 0.0, "z": height * i as f64 / n as f64}));
    }
    for i in 1..=n {
        elements.insert(i.to_string(), json!({"id": i, "type": "frame", "nodeI": i, "nodeJ": i + 1, "materialId": 1, "sectionId": 1}));
    }
    json!({
        "nodes": nodes,
        "materials": {"1": {"id": 1, "e": E_MPA, "nu": 0.3}},
        "sections": {"1": {"id": 1, "a": 0.01, "iy": 1e-4, "iz": 1e-4, "j": 1e-5}},
        "elements": elements,
        "supports": {"1": fixed(1)},
        "loads": [{"type": "nodal", "data": {"nodeId": n + 1, "fx": 0.0, "fy": 0.0, "fz": -p, "mx": 0.0, "my": 0.0, "mz": 0.0}}]
    })
}

/// A simply supported 3D beam along x with a uniform load `q` (kN/m, in −z) on every element.
pub fn simple_beam_udl_3d(n: usize, length: f64, q: f64) -> Value {
    let mut model = cantilever_3d(n, length, 0.0);
    model["supports"] = json!({
        "1": {"nodeId": 1, "rx": true, "ry": true, "rz": true, "rrx": true, "rry": false, "rrz": false},
        "2": {"nodeId": n + 1, "rx": false, "ry": true, "rz": true, "rrx": false, "rry": false, "rrz": false}
    });
    model["loads"] = Value::Array(
        (1..=n).map(|e| json!({"type": "distributed", "data": {"elementId": e, "qYI": 0.0, "qYJ": 0.0, "qZI": -q, "qZJ": -q}})).collect(),
    );
    model
}

/// A one-bay, `stories`-storey 3D frame on a `bays_x` × `bays_y` grid: columns 3.5 m, bays 6 m,
/// fixed bases, gravity on the beams and a lateral load at each floor. The size test models.
pub fn building_3d(bays_x: usize, bays_y: usize, stories: usize) -> Value {
    let (nx, ny) = (bays_x + 1, bays_y + 1);
    let id = |i: usize, j: usize, k: usize| k * nx * ny + j * nx + i + 1;
    let mut nodes = serde_json::Map::new();
    let mut elements = serde_json::Map::new();
    let mut supports = serde_json::Map::new();
    let mut loads = Vec::new();
    for k in 0..=stories {
        for j in 0..ny {
            for i in 0..nx {
                let n = id(i, j, k);
                nodes.insert(n.to_string(), json!({"id": n, "x": 6.0 * i as f64, "y": 6.0 * j as f64, "z": 3.5 * k as f64}));
                if k == 0 {
                    supports.insert(n.to_string(), fixed(n));
                } else {
                    loads.push(json!({"type": "nodal", "data": {"nodeId": n, "fx": 2.0, "fy": 1.0, "fz": 0.0, "mx": 0.0, "my": 0.0, "mz": 0.0}}));
                }
            }
        }
    }
    let mut e = 0;
    let mut add = |elements: &mut serde_json::Map<String, Value>, a: usize, b: usize, section: usize, loads: &mut Vec<Value>| {
        e += 1;
        elements.insert(e.to_string(), json!({"id": e, "type": "frame", "nodeI": a, "nodeJ": b, "materialId": 1, "sectionId": section}));
        if section == 2 {
            loads.push(json!({"type": "distributed", "data": {"elementId": e, "qYI": 0.0, "qYJ": 0.0, "qZI": -15.0, "qZJ": -15.0}}));
        }
    };
    for k in 0..stories {
        for j in 0..ny {
            for i in 0..nx {
                add(&mut elements, id(i, j, k), id(i, j, k + 1), 1, &mut loads);
            }
        }
    }
    for k in 1..=stories {
        for j in 0..ny {
            for i in 0..nx {
                if i + 1 < nx {
                    add(&mut elements, id(i, j, k), id(i + 1, j, k), 2, &mut loads);
                }
                if j + 1 < ny {
                    add(&mut elements, id(i, j, k), id(i, j + 1, k), 2, &mut loads);
                }
            }
        }
    }
    json!({
        "nodes": nodes,
        "materials": {"1": {"id": 1, "e": 30_000.0, "nu": 0.2}},
        "sections": {
            "1": {"id": 1, "a": 0.16, "iy": 2.133e-3, "iz": 2.133e-3, "j": 3.6e-3},
            "2": {"id": 2, "a": 0.15, "iy": 3.125e-3, "iz": 1.125e-3, "j": 2.8e-3}
        },
        "elements": elements,
        "supports": supports,
        "loads": loads
    })
}

pub fn close(a: f64, b: f64, rel: f64) -> bool {
    (a - b).abs() <= rel * b.abs().max(1e-12)
}

pub fn node_disp<'a>(result: &'a Value, node: usize) -> &'a Value {
    result["displacements"].as_array().unwrap().iter().find(|d| d["nodeId"] == node).unwrap()
}
