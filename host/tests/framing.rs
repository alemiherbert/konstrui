//! Framing and the serve loop, on in-memory streams: partial reads, a stream that ends at every
//! possible byte, oversized frames, and many requests back to back.

mod common;
use common::config;
use konstrui_engine_host::frame::{self, ReadOutcome};
use konstrui_engine_host::serve;
use serde_json::Value;
use std::io::{self, Read, Write};

/// A reader that hands out at most `step` bytes per call, as a pipe may.
struct Trickle<'a> {
    data: &'a [u8],
    step: usize,
}

impl Read for Trickle<'_> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        let n = self.step.min(buf.len()).min(self.data.len());
        buf[..n].copy_from_slice(&self.data[..n]);
        self.data = &self.data[n..];
        Ok(n)
    }
}

/// A reader that is interrupted before every read, which must be retried, not reported.
struct Interrupting<'a> {
    data: &'a [u8],
    flip: bool,
}

impl Read for Interrupting<'_> {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        self.flip = !self.flip;
        if self.flip {
            return Err(io::Error::new(io::ErrorKind::Interrupted, "signal"));
        }
        let n = 3.min(buf.len()).min(self.data.len());
        buf[..n].copy_from_slice(&self.data[..n]);
        self.data = &self.data[n..];
        Ok(n)
    }
}

fn responses(mut out: &[u8]) -> Vec<Value> {
    let mut all = Vec::new();
    let mut buf = Vec::new();
    while frame::read_frame(&mut out, &mut buf, usize::MAX).unwrap() == ReadOutcome::Frame {
        all.push(serde_json::from_slice(&buf).unwrap());
    }
    all
}

fn ping(id: u64) -> Vec<u8> {
    frame::encode(format!("{{\"v\":1,\"id\":{id},\"method\":\"ping\"}}").as_bytes())
}

#[test]
fn frames_survive_any_read_size() {
    let mut stream = Vec::new();
    for id in 0..20 {
        stream.extend(ping(id));
    }
    for step in [1, 2, 3, 4, 5, 7, 64, 4096] {
        let mut out = Vec::new();
        let code = serve(&mut Trickle { data: &stream, step }, &mut out, &config(), 1 << 20);
        assert_eq!(code, 0);
        let r = responses(&out);
        assert_eq!(r.len(), 20, "step {step}");
        for (i, v) in r.iter().enumerate() {
            assert_eq!(v["id"], i as u64);
            assert_eq!(v["result"]["pong"], true);
        }
    }
}

#[test]
fn interrupted_reads_are_retried() {
    let stream: Vec<u8> = (0..5).flat_map(ping).collect();
    let mut out = Vec::new();
    assert_eq!(serve(&mut Interrupting { data: &stream, flip: false }, &mut out, &config(), 1 << 20), 0);
    assert_eq!(responses(&out).len(), 5);
}

#[test]
fn a_stream_cut_at_any_byte_is_handled() {
    let one = ping(1);
    let stream: Vec<u8> = [one.clone(), one.clone()].concat();
    for cut in 0..=stream.len() {
        let mut out = Vec::new();
        let code = serve(&mut &stream[..cut], &mut out, &config(), 1 << 20);
        let whole = cut / one.len();
        let clean = cut % one.len() == 0;
        assert_eq!(code, if clean { 0 } else { 3 }, "cut at {cut}");
        assert_eq!(responses(&out).len(), whole, "cut at {cut}");
    }
}

#[test]
fn an_empty_frame_is_a_bad_request_and_the_stream_goes_on() {
    let stream = [frame::encode(b""), ping(2)].concat();
    let mut out = Vec::new();
    assert_eq!(serve(&mut &stream[..], &mut out, &config(), 1 << 20), 0);
    let r = responses(&out);
    assert_eq!(r[0]["error"]["code"], "bad_request");
    assert_eq!(r[1]["id"], 2);
}

#[test]
fn an_oversized_frame_is_skipped_and_the_stream_stays_in_step() {
    let big = vec![b'x'; 5000];
    let stream = [ping(1), frame::encode(&big), ping(3)].concat();
    let mut out = Vec::new();
    assert_eq!(serve(&mut Trickle { data: &stream, step: 333 }, &mut out, &config(), 4096), 0);
    let r = responses(&out);
    assert_eq!(r.len(), 3);
    assert_eq!(r[0]["id"], 1);
    assert_eq!(r[1]["error"]["code"], "frame_too_large");
    assert!(r[1]["id"].is_null());
    assert_eq!(r[2]["id"], 3);
}

#[test]
fn an_oversized_frame_cut_short_stops_with_a_read_error() {
    let mut stream = (1_000_000u32).to_le_bytes().to_vec();
    stream.extend(vec![b'x'; 100]);
    let mut out = Vec::new();
    assert_eq!(serve(&mut &stream[..], &mut out, &config(), 4096), 3);
}

#[test]
fn a_huge_announced_length_does_not_allocate_before_bytes_arrive() {
    // Announces 900 MB, then the sender dies. The host must stop cleanly without having filled
    // 900 MB of memory first.
    let mut stream = (900_000_000u32).to_le_bytes().to_vec();
    stream.extend(b"{\"v\":1");
    let mut out = Vec::new();
    let before = konstrui_engine_host::memory::memory_use().peak.unwrap_or(0);
    assert_eq!(serve(&mut &stream[..], &mut out, &config(), frame::DEFAULT_MAX_FRAME_BYTES), 3);
    let after = konstrui_engine_host::memory::memory_use().peak.unwrap_or(0);
    if cfg!(target_os = "linux") {
        assert!(after - before < 300 << 20, "peak grew by {} bytes", after - before);
    }
}

#[test]
fn shutdown_stops_before_later_frames() {
    let stream = [ping(1), frame::encode(br#"{"v":1,"id":2,"method":"shutdown"}"#), ping(3)].concat();
    let mut out = Vec::new();
    assert_eq!(serve(&mut &stream[..], &mut out, &config(), 1 << 20), 0);
    let r = responses(&out);
    assert_eq!(r.len(), 2);
    assert_eq!(r[1]["result"]["stopping"], true);
}

#[test]
fn a_broken_output_stops_with_a_write_error() {
    struct Broken;
    impl Write for Broken {
        fn write(&mut self, _: &[u8]) -> io::Result<usize> {
            Err(io::Error::new(io::ErrorKind::BrokenPipe, "gone"))
        }
        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }
    let stream = ping(1);
    assert_eq!(serve(&mut &stream[..], &mut Broken, &config(), 1 << 20), 4);
}

#[test]
fn ten_thousand_requests_in_one_stream() {
    let mut stream = Vec::new();
    for id in 0..10_000u64 {
        if id % 10 == 7 {
            stream.extend(frame::encode(b"garbage"));
        } else {
            stream.extend(ping(id));
        }
    }
    let mut out = Vec::new();
    assert_eq!(serve(&mut &stream[..], &mut out, &config(), 1 << 20), 0);
    let r = responses(&out);
    assert_eq!(r.len(), 10_000);
    for (i, v) in r.iter().enumerate() {
        if i % 10 == 7 {
            assert_eq!(v["error"]["code"], "bad_request");
        } else {
            assert_eq!(v["id"], i as u64);
        }
    }
}

#[test]
fn encode_and_read_round_trip_any_body() {
    use rand::{Rng, SeedableRng};
    let mut rng = rand::rngs::StdRng::seed_from_u64(1);
    let mut stream = Vec::new();
    let mut bodies = Vec::new();
    for _ in 0..500 {
        let n = rng.gen_range(0..5000);
        let body: Vec<u8> = (0..n).map(|_| rng.gen()).collect();
        stream.extend(frame::encode(&body));
        bodies.push(body);
    }
    let mut r = Trickle { data: &stream, step: 977 };
    let mut buf = Vec::new();
    for b in &bodies {
        assert_eq!(frame::read_frame(&mut r, &mut buf, usize::MAX).unwrap(), ReadOutcome::Frame);
        assert_eq!(&buf, b);
    }
    assert_eq!(frame::read_frame(&mut r, &mut buf, usize::MAX).unwrap(), ReadOutcome::Eof);
}
