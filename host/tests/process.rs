//! The real program, run as a child process the way the Revit client runs it: over pipes, with
//! stdout reserved for frames.

use konstrui_engine_host::frame::{self, ReadOutcome};
use serde_json::{json, Value};
use std::io::{Read, Write};
use std::process::{Child, ChildStdin, ChildStdout, Command, Stdio};

struct Host {
    child: Child,
    stdin: Option<ChildStdin>,
    stdout: ChildStdout,
}

impl Host {
    fn start(args: &[&str], hooks: bool) -> Host {
        let mut cmd = Command::new(env!("CARGO_BIN_EXE_konstrui-engine"));
        cmd.args(args).stdin(Stdio::piped()).stdout(Stdio::piped()).stderr(Stdio::piped());
        if hooks {
            cmd.env("KONSTRUI_ENGINE_TEST_HOOKS", "1");
        }
        let mut child = cmd.spawn().expect("start the engine");
        let stdin = child.stdin.take();
        let stdout = child.stdout.take().unwrap();
        Host { child, stdin, stdout }
    }

    fn send_raw(&mut self, bytes: &[u8]) {
        let w = self.stdin.as_mut().unwrap();
        w.write_all(bytes).unwrap();
        w.flush().unwrap();
    }

    fn read(&mut self) -> Option<Value> {
        let mut buf = Vec::new();
        match frame::read_frame(&mut self.stdout, &mut buf, usize::MAX).unwrap() {
            ReadOutcome::Frame => Some(serde_json::from_slice(&buf).expect("frame holds JSON")),
            _ => None,
        }
    }

    fn call(&mut self, id: u64, method: &str, params: Value) -> Value {
        let req = json!({"v": 1, "id": id, "method": method, "params": params});
        self.send_raw(&frame::encode(&serde_json::to_vec(&req).unwrap()));
        let r = self.read().expect("a response");
        assert_eq!(r["id"], id);
        r
    }

    fn close_and_wait(mut self) -> (i32, String) {
        drop(self.stdin.take());
        let mut rest = Vec::new();
        self.stdout.read_to_end(&mut rest).unwrap();
        assert!(rest.is_empty(), "stray bytes on stdout after the last frame: {}", String::from_utf8_lossy(&rest));
        let out = self.child.wait_with_output().unwrap();
        (out.status.code().unwrap_or(-1), String::from_utf8_lossy(&out.stderr).into_owned())
    }
}

fn cantilever() -> Value {
    json!({
        "nodes": {"1": {"id": 1, "x": 0.0, "y": 0.0, "z": 0.0}, "2": {"id": 2, "x": 4.0, "y": 0.0, "z": 0.0}},
        "materials": {"1": {"id": 1, "e": 200000.0, "nu": 0.3}},
        "sections": {"1": {"id": 1, "a": 0.01, "iy": 1e-4, "iz": 1e-4, "j": 1e-5}},
        "elements": {"1": {"id": 1, "type": "frame", "nodeI": 1, "nodeJ": 2, "materialId": 1, "sectionId": 1}},
        "supports": {"1": {"nodeId": 1, "rx": true, "ry": true, "rz": true, "rrx": true, "rry": true, "rrz": true}},
        "loads": [{"type": "nodal", "data": {"nodeId": 2, "fx": 0.0, "fy": 0.0, "fz": -10.0, "mx": 0.0, "my": 0.0, "mz": 0.0}}]
    })
}

#[test]
fn solves_over_pipes_and_exits_cleanly_when_stdin_closes() {
    let mut h = Host::start(&[], false);
    let r = h.call(1, "linear3d", json!({"input": cantilever()}));
    let uz = r["result"]["displacements"].as_array().unwrap().iter().find(|d| d["nodeId"] == 2).unwrap()["uz"].as_f64().unwrap();
    let expected = -10.0 * 4f64.powi(3) / (3.0 * 200e6 * 1e-4);
    assert!((uz - expected).abs() < 1e-9 * expected.abs(), "{uz} vs {expected}");
    let (code, _) = h.close_and_wait();
    assert_eq!(code, 0);
}

#[test]
fn version_flag_and_bad_arguments() {
    let out = Command::new(env!("CARGO_BIN_EXE_konstrui-engine")).arg("--version").output().unwrap();
    assert!(out.status.success());
    assert!(String::from_utf8_lossy(&out.stdout).contains("konstrui-engine"));
    for bad in [&["--nope"][..], &["--max-frame-bytes"], &["--max-frame-bytes", "0"], &["--max-frame-bytes", "x"], &["--max-frame-bytes", "99999999999"]] {
        let out = Command::new(env!("CARGO_BIN_EXE_konstrui-engine")).args(bad).stdin(Stdio::null()).output().unwrap();
        assert_eq!(out.status.code(), Some(2), "{bad:?}");
        assert!(out.stdout.is_empty());
    }
}

#[test]
fn test_hooks_are_off_unless_switched_on() {
    let mut h = Host::start(&[], false);
    assert_eq!(h.call(1, "test.print", json!({"text": "x"}))["error"]["code"], "unknown_method");
    h.close_and_wait();
}

#[test]
fn engine_prints_never_reach_stdout() {
    let mut h = Host::start(&[], true);
    for i in 0..20 {
        let r = h.call(i, "test.print", json!({"text": format!("noise {i}\n{{\"v\":1}}")}));
        assert_eq!(r["ok"], true);
    }
    assert_eq!(h.call(99, "ping", json!(null))["result"]["pong"], true);
    let (code, stderr) = h.close_and_wait();
    assert_eq!(code, 0);
    assert!(stderr.contains("noise 19"), "prints go to stderr: {stderr}");
}

#[test]
fn panics_are_answered_and_the_process_keeps_serving() {
    let mut h = Host::start(&[], true);
    for i in 0..100 {
        assert_eq!(h.call(i * 2, "test.panic", json!({"text": "boom"}))["error"]["code"], "internal_panic");
        assert_eq!(h.call(i * 2 + 1, "linear3d", json!({"input": cantilever()}))["ok"], true);
    }
    assert_eq!(h.close_and_wait().0, 0);
}

#[test]
fn an_abort_ends_the_process_without_a_partial_frame() {
    let mut h = Host::start(&[], true);
    h.send_raw(&frame::encode(br#"{"v":1,"id":1,"method":"test.abort"}"#));
    assert!(h.read().is_none(), "no frame after an abort");
    let status = h.child.wait().unwrap();
    assert!(!status.success());
}

#[test]
fn a_frame_cut_short_exits_with_code_3() {
    let mut h = Host::start(&[], false);
    let f = frame::encode(br#"{"v":1,"id":1,"method":"ping"}"#);
    h.send_raw(&f[..f.len() - 3]);
    let (code, stderr) = h.close_and_wait();
    assert_eq!(code, 3);
    assert!(stderr.contains("frame"), "{stderr}");
}

#[test]
fn the_frame_limit_flag_is_applied() {
    let mut h = Host::start(&["--max-frame-bytes", "1000"], true);
    let big = json!({"v": 1, "id": 1, "method": "test.echo", "params": {"x": "y".repeat(2000)}});
    h.send_raw(&frame::encode(&serde_json::to_vec(&big).unwrap()));
    assert_eq!(h.read().unwrap()["error"]["code"], "frame_too_large");
    assert_eq!(h.call(2, "ping", json!(null))["ok"], true);
    assert_eq!(h.close_and_wait().0, 0);
}

#[test]
fn shutdown_exits_zero() {
    let mut h = Host::start(&[], false);
    assert_eq!(h.call(1, "shutdown", json!(null))["result"]["stopping"], true);
    assert_eq!(h.close_and_wait().0, 0);
}

#[test]
fn large_payloads_round_trip_and_memory_is_released_after() {
    let mut h = Host::start(&[], true);
    let text = "z".repeat(100 << 20);
    let r = h.call(1, "test.echo", json!({"text": text}));
    assert_eq!(r["result"]["text"].as_str().unwrap().len(), 100 << 20);
    drop(r);
    let after = h.call(2, "ping", json!(null));
    if cfg!(target_os = "linux") {
        let peak = after["stats"]["peakRssBytes"].as_u64().unwrap();
        let now = after["stats"]["rssBytes"].as_u64().unwrap();
        assert!(peak > 200 << 20, "peak {peak}");
        assert!(now < 120 << 20, "buffers kept after a large request: {now} bytes resident");
    }
    assert_eq!(h.close_and_wait().0, 0);
}

#[test]
fn pipelined_requests_are_answered_in_order() {
    let mut h = Host::start(&[], false);
    let mut batch = Vec::new();
    for id in 0..2000u64 {
        let method = if id % 3 == 0 { "linear3d" } else { "ping" };
        let params = if id % 3 == 0 { json!({"input": cantilever()}) } else { json!(null) };
        batch.extend(frame::encode(&serde_json::to_vec(&json!({"v": 1, "id": id, "method": method, "params": params})).unwrap()));
    }
    // Write from another thread so neither side blocks on a full pipe.
    let mut stdin = h.stdin.take().unwrap();
    let writer = std::thread::spawn(move || {
        stdin.write_all(&batch).unwrap();
    });
    for id in 0..2000u64 {
        let r = h.read().unwrap();
        assert_eq!(r["id"], id);
        assert_eq!(r["ok"], true);
    }
    writer.join().unwrap();
    assert_eq!(h.close_and_wait().0, 0);
}

#[test]
fn many_hosts_side_by_side() {
    let workers: Vec<_> = (0..8)
        .map(|w| {
            std::thread::spawn(move || {
                let mut h = Host::start(&[], false);
                for i in 0..200 {
                    assert_eq!(h.call(w * 1000 + i, "linear3d", json!({"input": cantilever()}))["ok"], true);
                }
                h.close_and_wait().0
            })
        })
        .collect();
    for w in workers {
        assert_eq!(w.join().unwrap(), 0);
    }
}
