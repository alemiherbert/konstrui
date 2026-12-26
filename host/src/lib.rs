//! Konstrui's engine host: the analysis engine as a separate program.
//!
//! The Revit add-in starts `konstrui-engine` and keeps it running. Each request is one frame on
//! the host's stdin and each response one frame on its stdout (see [`frame`]). The host answers
//! requests one at a time, in order. A panic inside an analysis is caught and answered as an
//! error, and the host keeps serving; anything worse (a stack overflow, running out of memory,
//! being killed) ends the process, which the client sees and recovers from.
//!
//! The wire contract is described in `host/PROTOCOL.md`.

pub mod frame;
pub mod memory;
mod methods;
pub mod stdio;

use serde::Deserialize;
use serde_json::value::RawValue;
use std::borrow::Cow;
use std::cell::RefCell;
use std::io::Write as _;
use std::panic::{self, AssertUnwindSafe};
use std::time::Instant;

pub use methods::method_names;

/// Name of the wire protocol, reported by `engine.info`.
pub const PROTOCOL: &str = "konstrui.engine";
/// Version of the wire protocol. A request whose `v` differs is refused.
pub const PROTOCOL_VERSION: u32 = 1;
/// Version of this host program.
pub const HOST_VERSION: &str = env!("CARGO_PKG_VERSION");

/// How the host was started.
#[derive(Debug, Clone, Default)]
pub struct Config {
    /// Enables the `test.*` methods (panic, abort, sleep, allocate, print, echo, exit) that the
    /// test suites use to break the host on purpose. Off unless `KONSTRUI_ENGINE_TEST_HOOKS=1`.
    pub test_hooks: bool,
}

/// What the main loop should do after a response is written.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum After {
    Continue,
    Shutdown,
}

/// Error codes a response can carry in `error.code`.
pub mod codes {
    /// The frame was not a valid request envelope.
    pub const BAD_REQUEST: &str = "bad_request";
    /// `v` was not [`super::PROTOCOL_VERSION`].
    pub const UNSUPPORTED_VERSION: &str = "unsupported_version";
    /// No method of that name.
    pub const UNKNOWN_METHOD: &str = "unknown_method";
    /// `params` did not match what the method takes (a field missing, a wrong type, a value out
    /// of range). The message says where.
    pub const INVALID_INPUT: &str = "invalid_input";
    /// The engine read the model and refused or failed to analyse it (an unstable structure, a
    /// singular matrix, a result that would not be finite). `details` holds the engine's
    /// structured diagnostics when it gave them.
    pub const ANALYSIS_FAILED: &str = "analysis_failed";
    /// The engine panicked. The host caught it and is still serving.
    pub const INTERNAL_PANIC: &str = "internal_panic";
    /// The frame was larger than the host accepts. Sent with `id: null`.
    pub const FRAME_TOO_LARGE: &str = "frame_too_large";
}

/// A method's failure, before it is written as a response.
#[derive(Debug, Clone, PartialEq)]
pub struct MethodError {
    pub code: &'static str,
    pub message: String,
    /// Extra JSON the engine gave with the error (its structured diagnostics), if any.
    pub details: Option<serde_json::Value>,
}

impl MethodError {
    pub fn new(code: &'static str, message: impl Into<String>) -> Self {
        Self { code, message: message.into(), details: None }
    }

    /// An engine error string. The engine sends some refusals as a JSON object with a
    /// `message` and `structuredDiagnostics`; those keep their structure as `details`.
    pub fn engine(text: String) -> Self {
        if text.starts_with('{') {
            if let Ok(serde_json::Value::Object(obj)) = serde_json::from_str::<serde_json::Value>(&text) {
                let message = obj.get("message").and_then(|m| m.as_str()).unwrap_or("The engine refused the analysis").to_string();
                return Self { code: codes::ANALYSIS_FAILED, message, details: Some(serde_json::Value::Object(obj)) };
            }
        }
        Self::new(codes::ANALYSIS_FAILED, text)
    }
}

/// Time spent in each phase of a request, reported in `stats`.
#[derive(Debug, Default, Clone, Copy)]
pub struct Timings {
    pub parse_ms: f64,
    pub solve_ms: f64,
    pub write_ms: f64,
}

pub(crate) fn ms_since(t: Instant) -> f64 {
    t.elapsed().as_secs_f64() * 1e3
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Envelope<'a> {
    v: u32,
    id: u64,
    #[serde(borrow)]
    method: Cow<'a, str>,
    #[serde(borrow, default)]
    params: Option<&'a RawValue>,
}

/// Recovers the id of a request whose envelope is otherwise unusable, so the error can still be
/// matched to it.
fn salvage_id(request: &[u8]) -> Option<u64> {
    #[derive(Deserialize)]
    struct IdOnly {
        id: Option<u64>,
    }
    serde_json::from_slice::<IdOnly>(request).ok().and_then(|x| x.id)
}

thread_local! {
    static LAST_PANIC: RefCell<Option<String>> = const { RefCell::new(None) };
}

/// Installs a panic hook that records where a panic happened (for the error response) and still
/// prints the usual message on stderr.
pub fn install_panic_hook() {
    let default = panic::take_hook();
    panic::set_hook(Box::new(move |info| {
        let location = info.location().map(|l| format!(" at {}:{}", l.file(), l.line())).unwrap_or_default();
        LAST_PANIC.with(|p| *p.borrow_mut() = Some(location));
        default(info);
    }));
}

fn panic_message(payload: Box<dyn std::any::Any + Send>) -> String {
    let text = if let Some(s) = payload.downcast_ref::<&str>() {
        (*s).to_string()
    } else if let Some(s) = payload.downcast_ref::<String>() {
        s.clone()
    } else {
        "unknown panic".to_string()
    };
    let location = LAST_PANIC.with(|p| p.borrow_mut().take()).unwrap_or_default();
    format!("The engine panicked{location}: {text}")
}

/// Answers one request. `out` receives a whole frame (length prefix included), ready to write.
pub fn handle(request: &[u8], out: &mut Vec<u8>, config: &Config) -> After {
    frame::begin(out);
    let envelope = match serde_json::from_slice::<Envelope>(request) {
        Ok(e) => e,
        Err(e) => {
            write_error(out, salvage_id(request), &MethodError::new(codes::BAD_REQUEST, format!("Not a valid request: {e}")), None);
            return After::Continue;
        }
    };
    if envelope.v != PROTOCOL_VERSION {
        let err = MethodError::new(
            codes::UNSUPPORTED_VERSION,
            format!("This host speaks protocol version {PROTOCOL_VERSION}; the request used version {}", envelope.v),
        );
        write_error(out, Some(envelope.id), &err, None);
        return After::Continue;
    }
    let Some(method) = methods::find(&envelope.method, config) else {
        let err = MethodError::new(codes::UNKNOWN_METHOD, format!("No method named \"{}\"", envelope.method));
        write_error(out, Some(envelope.id), &err, None);
        return After::Continue;
    };

    let head = format!("{{\"v\":{PROTOCOL_VERSION},\"id\":{},\"ok\":true,\"result\":", envelope.id);
    out.extend_from_slice(head.as_bytes());
    let mark = out.len();
    let mut timings = Timings::default();
    let outcome = panic::catch_unwind(AssertUnwindSafe(|| (method.run)(envelope.params, out, &mut timings, config)));
    let outcome = match outcome {
        Ok(r) => r,
        Err(payload) => Err(MethodError::new(codes::INTERNAL_PANIC, panic_message(payload))),
    };
    match outcome {
        Ok(()) => {
            write_stats(out, &timings);
            out.push(b'}');
        }
        Err(err) => {
            out.truncate(mark);
            frame::begin(out);
            write_error(out, Some(envelope.id), &err, Some(&timings));
        }
    }
    if frame::finish(out).is_err() {
        let err = MethodError::new(codes::ANALYSIS_FAILED, "The result is larger than 4 GiB, the most one frame can carry");
        frame::begin(out);
        write_error(out, Some(envelope.id), &err, Some(&timings));
        let _ = frame::finish(out);
    }
    if method.shutdown { After::Shutdown } else { After::Continue }
}

/// Writes an error response for an oversized frame (`id: null`).
pub fn frame_too_large(out: &mut Vec<u8>, len: u64, max: usize) {
    frame::begin(out);
    let err = MethodError::new(codes::FRAME_TOO_LARGE, format!("The request was {len} bytes; this host accepts at most {max}"));
    write_error(out, None, &err, None);
}

fn write_error(out: &mut Vec<u8>, id: Option<u64>, err: &MethodError, timings: Option<&Timings>) {
    let id = id.map_or_else(|| "null".to_string(), |i| i.to_string());
    let mut error = serde_json::json!({ "code": err.code, "message": err.message });
    if let Some(d) = &err.details {
        error["details"] = d.clone();
    }
    let _ = write!(out, "{{\"v\":{PROTOCOL_VERSION},\"id\":{id},\"ok\":false,\"error\":");
    let _ = serde_json::to_writer(&mut *out, &error);
    if let Some(t) = timings {
        write_stats(out, t);
    }
    out.push(b'}');
    let _ = frame::finish(out);
}

fn write_stats(out: &mut Vec<u8>, t: &Timings) {
    let mem = memory::memory_use();
    let num = |v: Option<u64>| v.map_or_else(|| "null".to_string(), |b| b.to_string());
    let _ = write!(
        out,
        ",\"stats\":{{\"parseMs\":{:.3},\"solveMs\":{:.3},\"writeMs\":{:.3},\"rssBytes\":{},\"peakRssBytes\":{}}}",
        t.parse_ms,
        t.solve_ms,
        t.write_ms,
        num(mem.current),
        num(mem.peak)
    );
}

/// Runs the host on the given streams until the input closes or `shutdown` is called. Returns
/// the process exit code.
pub fn serve<R: std::io::Read, W: std::io::Write>(input: &mut R, output: &mut W, config: &Config, max_frame: usize) -> i32 {
    let mut request = Vec::new();
    let mut response = Vec::new();
    loop {
        match frame::read_frame(input, &mut request, max_frame) {
            Ok(frame::ReadOutcome::Frame) => {
                let after = handle(&request, &mut response, config);
                if let Err(e) = frame::write_frame(output, &response) {
                    eprintln!("konstrui-engine: could not write a response ({e}); stopping");
                    return 4;
                }
                frame::trim(&mut request);
                frame::trim(&mut response);
                if after == After::Shutdown {
                    return 0;
                }
            }
            Ok(frame::ReadOutcome::TooLarge(len)) => {
                frame_too_large(&mut response, len, max_frame);
                if let Err(e) = frame::write_frame(output, &response) {
                    eprintln!("konstrui-engine: could not write a response ({e}); stopping");
                    return 4;
                }
            }
            Ok(frame::ReadOutcome::Eof) => return 0,
            Err(e) => {
                eprintln!("konstrui-engine: could not read a request ({e}); stopping");
                return 3;
            }
        }
    }
}
