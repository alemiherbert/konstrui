//! The host's own memory use, reported with every response so the client can see what a model
//! cost and restart a host that is holding on to too much. No extra crates: the two system calls
//! are declared here.

#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct MemoryUse {
    /// Resident memory now (working set on Windows), in bytes.
    pub current: Option<u64>,
    /// Most resident memory since the host started, in bytes.
    pub peak: Option<u64>,
}

#[cfg(target_os = "linux")]
pub fn memory_use() -> MemoryUse {
    let Ok(status) = std::fs::read_to_string("/proc/self/status") else { return MemoryUse::default() };
    let field = |name: &str| -> Option<u64> {
        let line = status.lines().find(|l| l.starts_with(name))?;
        let kb: u64 = line[name.len()..].trim().trim_end_matches("kB").trim().parse().ok()?;
        Some(kb * 1024)
    };
    MemoryUse { current: field("VmRSS:"), peak: field("VmHWM:") }
}

#[cfg(windows)]
pub fn memory_use() -> MemoryUse {
    #[repr(C)]
    #[derive(Default)]
    #[allow(non_snake_case)]
    struct ProcessMemoryCounters {
        cb: u32,
        PageFaultCount: u32,
        PeakWorkingSetSize: usize,
        WorkingSetSize: usize,
        QuotaPeakPagedPoolUsage: usize,
        QuotaPagedPoolUsage: usize,
        QuotaPeakNonPagedPoolUsage: usize,
        QuotaNonPagedPoolUsage: usize,
        PagefileUsage: usize,
        PeakPagefileUsage: usize,
    }
    #[link(name = "kernel32")]
    extern "system" {
        fn GetCurrentProcess() -> *mut core::ffi::c_void;
        fn K32GetProcessMemoryInfo(process: *mut core::ffi::c_void, counters: *mut ProcessMemoryCounters, cb: u32) -> i32;
    }
    let mut c = ProcessMemoryCounters { cb: std::mem::size_of::<ProcessMemoryCounters>() as u32, ..Default::default() };
    // SAFETY: the counters struct matches PROCESS_MEMORY_COUNTERS and `cb` says its size.
    let ok = unsafe { K32GetProcessMemoryInfo(GetCurrentProcess(), &mut c, c.cb) };
    if ok == 0 {
        return MemoryUse::default();
    }
    MemoryUse { current: Some(c.WorkingSetSize as u64), peak: Some(c.PeakWorkingSetSize as u64) }
}

#[cfg(not(any(target_os = "linux", windows)))]
pub fn memory_use() -> MemoryUse {
    MemoryUse::default()
}
