//! Mutation fuzzing. Valid requests are damaged at random, byte by byte and value by value, and
//! every answer must still be one well-formed response frame. A request that reaches the solver
//! and makes it panic is counted and reported: the host survives it (that is checked too), but it
//! points at an engine bug worth knowing about.
//!
//! Iteration counts can be raised with KONSTRUI_FUZZ_ITERS for a long run.

mod common;
use common::*;
use rand::rngs::StdRng;
use rand::{Rng, SeedableRng};
use serde_json::{json, Value};

fn iters(default: usize) -> usize {
    std::env::var("KONSTRUI_FUZZ_ITERS").ok().and_then(|s| s.parse().ok()).unwrap_or(default)
}

fn seeds() -> Vec<Value> {
    let m = cantilever_3d(4, 3.0, -10.0);
    let b = building_3d(2, 1, 2);
    let col = column_3d(4, 3.0, -100.0);
    let mut densities = serde_json::Map::new();
    for id in m["materials"].as_object().unwrap().keys() {
        densities.insert(id.clone(), json!(7850.0));
    }
    vec![
        request(1, "linear3d", json!({"input": m})),
        request(2, "linear3d", json!({"input": b})),
        request(3, "buckling3d", json!({"input": col, "options": {"numModes": 2}})),
        request(4, "pdelta3d", json!({"input": col, "options": {"maxIter": 20, "tolerance": 1e-6}})),
        request(5, "modal3d", json!({"input": {"solver": m, "densities": densities}, "options": {"numModes": 3}})),
        request(6, "kinematics3d", json!({"input": b})),
        request(7, "corotational3d", json!({"input": m, "options": {"maxIter": 20, "tolerance": 1e-6, "nIncrements": 2}})),
        request(8, "ping", Value::Null),
    ]
}

/// Sends a body, checks the frame and envelope, and returns the error code if any.
fn send(body: &[u8]) -> Option<String> {
    let t = std::time::Instant::now();
    let out = raw_call(body);
    let took = t.elapsed();
    if took.as_secs_f64() > 2.0 {
        let text = String::from_utf8_lossy(body);
        eprintln!("slow request ({:.1} s): {}", took.as_secs_f64(), &text[..text.len().min(400)]);
    }
    let v: Value = serde_json::from_slice(&out).unwrap_or_else(|e| panic!("response is not JSON ({e})"));
    check_envelope(&v);
    v["error"]["code"].as_str().map(str::to_string)
}

fn mutate_bytes(rng: &mut StdRng, mut b: Vec<u8>) -> Vec<u8> {
    for _ in 0..rng.gen_range(1..=4) {
        if b.is_empty() {
            b.push(rng.gen());
            continue;
        }
        let i = rng.gen_range(0..b.len());
        match rng.gen_range(0..7) {
            0 => b[i] = rng.gen(),
            1 => b[i] ^= 1 << rng.gen_range(0..8),
            2 => {
                b.remove(i);
            }
            3 => b.insert(i, *b"{}[]\",:0-.eE\\ntu".get(rng.gen_range(0..16)).unwrap()),
            4 => b.truncate(i),
            5 => {
                let j = rng.gen_range(i..b.len());
                let chunk = b[i..=j.min(i + 64)].to_vec();
                let k = rng.gen_range(0..b.len());
                b.splice(k..k, chunk);
            }
            _ => b[i] = b"0123456789"[rng.gen_range(0..10)],
        }
    }
    b
}

fn wild_value(rng: &mut StdRng) -> Value {
    match rng.gen_range(0..16) {
        0 => json!(0),
        1 => json!(-1),
        2 => json!(1e308),
        3 => json!(-1e308),
        4 => json!(1e-308),
        5 => json!(u64::MAX),
        6 => json!(i64::MIN),
        7 => json!(""),
        8 => json!("x"),
        9 => Value::Null,
        10 => json!(true),
        11 => json!([]),
        12 => json!({}),
        13 => json!(rng.gen_range(-1e6..1e6)),
        14 => json!(rng.gen_range(0..40)),
        _ => json!(0.5),
    }
}

/// Changes, removes or adds one value somewhere in the tree.
fn mutate_value(rng: &mut StdRng, v: &mut Value, depth: usize) {
    match v {
        Value::Object(m) if !m.is_empty() => {
            let keys: Vec<String> = m.keys().cloned().collect();
            let k = &keys[rng.gen_range(0..keys.len())];
            match rng.gen_range(0..10) {
                0 if depth > 1 => {
                    m.remove(k);
                }
                1 => {
                    m.insert(format!("extra{}", rng.gen_range(0..3)), wild_value(rng));
                }
                2 if depth > 2 => {
                    // Duplicate an entry under another key (a second node, a second element...).
                    let val = m[k].clone();
                    m.insert(format!("{}", rng.gen_range(1..60)), val);
                }
                _ => {
                    let child = m.get_mut(k).unwrap();
                    if child.is_object() || child.is_array() {
                        mutate_value(rng, child, depth + 1)
                    } else {
                        *child = wild_value(rng)
                    }
                }
            }
        }
        Value::Array(a) if !a.is_empty() => {
            let i = rng.gen_range(0..a.len());
            match rng.gen_range(0..6) {
                0 => {
                    a.remove(i);
                }
                1 => {
                    let x = a[i].clone();
                    a.push(x)
                }
                _ => mutate_value(rng, &mut a[i], depth + 1),
            }
        }
        other => *other = wild_value(rng),
    }
}

#[test]
fn byte_mutations_always_get_a_well_formed_answer() {
    let seeds: Vec<Vec<u8>> = seeds().iter().map(|s| serde_json::to_vec(s).unwrap()).collect();
    let mut rng = StdRng::seed_from_u64(0xC0FFEE);
    let mut panics = 0;
    let n = iters(20_000);
    for _ in 0..n {
        let s = seeds[rng.gen_range(0..seeds.len())].clone();
        if send(&mutate_bytes(&mut rng, s)).as_deref() == Some("internal_panic") {
            panics += 1;
        }
    }
    eprintln!("byte mutations: {n} requests, {panics} reached an engine panic");
    assert_eq!(send(br#"{"v":1,"id":1,"method":"ping"}"#), None);
}

#[test]
fn value_mutations_always_get_a_well_formed_answer() {
    let seeds = seeds();
    let mut rng = StdRng::seed_from_u64(0xBEEF);
    let n = iters(6_000);
    let mut codes = std::collections::BTreeMap::<String, usize>::new();
    let mut panics = Vec::new();
    for _ in 0..n {
        let mut req = seeds[rng.gen_range(0..seeds.len())].clone();
        for _ in 0..rng.gen_range(1..=3) {
            if let Some(p) = req.get_mut("params") {
                mutate_value(&mut rng, p, 1);
            }
        }
        let body = serde_json::to_vec(&req).unwrap();
        if let Ok(path) = std::env::var("KONSTRUI_FUZZ_LAST") {
            std::fs::write(path, &body).unwrap();
        }
        let code = send(&body).unwrap_or_else(|| "ok".into());
        if code == "internal_panic" {
            let r: Value = serde_json::from_slice(&raw_call(&body)).unwrap();
            panics.push(r["error"]["message"].as_str().unwrap_or("").to_string());
        }
        *codes.entry(code).or_default() += 1;
    }
    eprintln!("value mutations: {n} requests: {codes:?}");
    panics.sort();
    panics.dedup();
    for p in &panics {
        eprintln!("engine panic: {p}");
    }
    assert_eq!(send(br#"{"v":1,"id":1,"method":"ping"}"#), None);
}
