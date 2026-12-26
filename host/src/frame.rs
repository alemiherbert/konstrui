//! Framing: every message in either direction is a 4-byte little-endian length followed by that
//! many bytes of UTF-8 JSON. A length prefix (rather than one message per line) lets each side
//! read exactly one message without scanning for a delimiter, and a model's JSON can hold any
//! bytes a JSON string can.

use std::io::{self, Read, Write};

/// Largest frame the host accepts unless told otherwise (`--max-frame-bytes`): 1 GiB.
pub const DEFAULT_MAX_FRAME_BYTES: usize = 1 << 30;

/// Buffers above this size are released after the message that needed them, so one huge model
/// does not pin its memory for the rest of the host's life.
pub const KEEP_BUFFER_BYTES: usize = 64 << 20;

#[derive(Debug, PartialEq, Eq)]
pub enum ReadOutcome {
    /// A whole frame is in the buffer.
    Frame,
    /// The other side closed the stream cleanly between frames.
    Eof,
    /// The frame announced more bytes than allowed. Its body has been read and dropped, so the
    /// stream is still in step and the next frame can be read.
    TooLarge(u64),
}

/// Reads one frame into `buf` (replacing its contents). A stream that ends inside a frame is an
/// `UnexpectedEof` error: the sender died mid-message.
pub fn read_frame<R: Read>(reader: &mut R, buf: &mut Vec<u8>, max: usize) -> io::Result<ReadOutcome> {
    let mut header = [0u8; 4];
    let mut got = 0;
    while got < 4 {
        match reader.read(&mut header[got..]) {
            Ok(0) if got == 0 => return Ok(ReadOutcome::Eof),
            Ok(0) => return Err(io::Error::new(io::ErrorKind::UnexpectedEof, "stream ended inside a frame header")),
            Ok(n) => got += n,
            Err(e) if e.kind() == io::ErrorKind::Interrupted => {}
            Err(e) => return Err(e),
        }
    }
    let len = u32::from_le_bytes(header) as u64;
    if len > max as u64 {
        let skipped = io::copy(&mut reader.take(len), &mut io::sink())?;
        if skipped != len {
            return Err(io::Error::new(io::ErrorKind::UnexpectedEof, "stream ended inside an oversized frame"));
        }
        return Ok(ReadOutcome::TooLarge(len));
    }
    let len = len as usize;
    buf.clear();
    // Reserve without zero-filling: pages are only touched as bytes arrive, so a large frame
    // costs one copy, and a sender that dies early does not leave a gigabyte of zeros behind.
    buf.reserve_exact(len);
    let got = reader.take(len as u64).read_to_end(buf)?;
    if got != len {
        return Err(io::Error::new(io::ErrorKind::UnexpectedEof, "stream ended inside a frame body"));
    }
    Ok(ReadOutcome::Frame)
}

/// Starts a frame in `out`: clears it and reserves the length prefix.
pub fn begin(out: &mut Vec<u8>) {
    out.clear();
    out.extend_from_slice(&[0, 0, 0, 0]);
}

/// Fills in the length prefix of a frame started with [`begin`]. Errors when the body is too
/// long for a u32 length.
pub fn finish(out: &mut [u8]) -> io::Result<()> {
    let body = out.len() - 4;
    let len = u32::try_from(body)
        .map_err(|_| io::Error::new(io::ErrorKind::InvalidData, format!("response of {body} bytes is too large for one frame")))?;
    out[..4].copy_from_slice(&len.to_le_bytes());
    Ok(())
}

/// Writes a finished frame and flushes it.
pub fn write_frame<W: Write>(writer: &mut W, frame: &[u8]) -> io::Result<()> {
    writer.write_all(frame)?;
    writer.flush()
}

/// Encodes one frame around `body`, for clients and tests.
pub fn encode(body: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(body.len() + 4);
    out.extend_from_slice(&(body.len() as u32).to_le_bytes());
    out.extend_from_slice(body);
    out
}

/// Drops a buffer's memory when it grew past [`KEEP_BUFFER_BYTES`].
pub fn trim(buf: &mut Vec<u8>) {
    if buf.capacity() > KEEP_BUFFER_BYTES {
        *buf = Vec::new();
    }
}
