//! Keeps the protocol stream clean. The host answers on stdout, but anything in the engine that
//! prints (a stray `println!`) would land in the middle of a frame and break the stream. So at
//! start-up the host takes a private copy of stdout for its frames and points the process's
//! stdout at stderr: prints still show up, on stderr, and can never corrupt a response.

use std::fs::File;
use std::io;

/// Takes the real stdout for the host's own use and sends the process's stdout to stderr.
#[cfg(unix)]
pub fn take_stdout() -> io::Result<File> {
    use std::os::fd::FromRawFd;
    use std::os::raw::c_int;
    extern "C" {
        fn dup(fd: c_int) -> c_int;
        fn dup2(old: c_int, new: c_int) -> c_int;
    }
    use std::io::Write;
    io::stdout().flush()?;
    // SAFETY: plain descriptor calls; the duplicate is owned by the returned File.
    unsafe {
        let private = dup(1);
        if private < 0 {
            return Err(io::Error::last_os_error());
        }
        if dup2(2, 1) < 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(File::from_raw_fd(private))
    }
}

/// Takes the real stdout for the host's own use and sends the process's stdout to stderr.
#[cfg(windows)]
pub fn take_stdout() -> io::Result<File> {
    use std::ffi::c_void;
    use std::os::windows::io::FromRawHandle;
    const STD_OUTPUT_HANDLE: u32 = -11i32 as u32;
    const STD_ERROR_HANDLE: u32 = -12i32 as u32;
    const INVALID_HANDLE_VALUE: *mut c_void = -1isize as *mut c_void;
    #[link(name = "kernel32")]
    extern "system" {
        fn GetStdHandle(which: u32) -> *mut c_void;
        fn SetStdHandle(which: u32, handle: *mut c_void) -> i32;
    }
    use std::io::Write;
    io::stdout().flush()?;
    // SAFETY: the stdout handle is handed to the returned File, which becomes its only user once
    // the process's standard output points at stderr. Rust's stdout looks the handle up on every
    // write, so later prints go to stderr.
    unsafe {
        let out = GetStdHandle(STD_OUTPUT_HANDLE);
        if out.is_null() || out == INVALID_HANDLE_VALUE {
            return Err(io::Error::new(io::ErrorKind::NotFound, "the host has no standard output"));
        }
        let err = GetStdHandle(STD_ERROR_HANDLE);
        if SetStdHandle(STD_OUTPUT_HANDLE, err) == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(File::from_raw_handle(out))
    }
}
