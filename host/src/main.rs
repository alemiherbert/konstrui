//! `konstrui-engine`: Konstrui's analysis engine as a separate program.
//!
//!   konstrui-engine [--max-frame-bytes N]
//!
//! Reads requests from stdin and writes responses to stdout, one length-prefixed JSON frame each
//! (host/PROTOCOL.md), until stdin closes or a `shutdown` request arrives. Diagnostics go to
//! stderr. Exit codes: 0 after a clean stop, 2 for bad command-line arguments, 3 when stdin broke
//! or ended inside a frame, 4 when stdout broke.

use konstrui_engine_host::{frame, install_panic_hook, serve, stdio, Config, HOST_VERSION, PROTOCOL, PROTOCOL_VERSION};
use std::io::{self, BufReader, BufWriter};

fn usage() -> ! {
    eprintln!("usage: konstrui-engine [--max-frame-bytes N] [--version]");
    std::process::exit(2);
}

fn main() {
    let mut max_frame = frame::DEFAULT_MAX_FRAME_BYTES;
    let mut args = std::env::args().skip(1);
    while let Some(arg) = args.next() {
        match arg.as_str() {
            "--max-frame-bytes" => {
                max_frame = args.next().and_then(|v| v.parse().ok()).filter(|&n: &usize| n > 0 && n <= u32::MAX as usize).unwrap_or_else(|| usage());
            }
            "--version" => {
                println!("konstrui-engine {HOST_VERSION} ({PROTOCOL} v{PROTOCOL_VERSION})");
                return;
            }
            _ => usage(),
        }
    }
    let config = Config { test_hooks: std::env::var("KONSTRUI_ENGINE_TEST_HOOKS").is_ok_and(|v| v == "1") };

    let out = match stdio::take_stdout() {
        Ok(f) => f,
        Err(e) => {
            eprintln!("konstrui-engine: could not set up the output stream: {e}");
            std::process::exit(4);
        }
    };
    install_panic_hook();
    let mut input = BufReader::with_capacity(1 << 20, io::stdin().lock());
    let mut output = BufWriter::with_capacity(1 << 20, out);
    let code = serve(&mut input, &mut output, &config, max_frame);
    std::process::exit(code);
}
