// Experimental boundary only. No target is attached by the shadow executable.
// The owner must first establish device identity and exclusive controller ownership.
use vigem_client::{Client, XGamepad, Xbox360Wired};
use windows_sys::Win32::UI::Input::XboxController::{XInputGetState, XINPUT_STATE};
pub enum Observation {
    Match([u8; 16]),
    Mismatch,
    Enumeration,
    Unavailable,
}
pub fn submit(
    target: &mut Xbox360Wired<Client>,
    expected: &XGamepad,
    verified_slot: Option<u32>,
) -> Result<Observation, vigem_client::Error> {
    target.update(expected)?;
    observe(expected, verified_slot)
}
const ENUMERATION: [i16; 4] = [-3356, -1869, -3255, -848];
fn observe(
    expected: &XGamepad,
    verified_slot: Option<u32>,
) -> Result<Observation, vigem_client::Error> {
    let Some(slot @ 0..=3) = verified_slot else {
        return Ok(Observation::Unavailable);
    };
    let mut state = std::mem::MaybeUninit::<XINPUT_STATE>::uninit();
    // SAFETY: bounded slot and writable ABI-compatible output. XInput initializes
    // the entire structure on success and retains no pointer.
    let state = unsafe {
        if XInputGetState(slot, state.as_mut_ptr()) != 0 {
            return Ok(Observation::Unavailable);
        }
        state.assume_init()
    };
    let observed = state.Gamepad;
    if observed.wButtons == expected.buttons.raw
        && observed.bLeftTrigger == expected.left_trigger
        && observed.bRightTrigger == expected.right_trigger
        && observed.sThumbLX == expected.thumb_lx
        && observed.sThumbLY == expected.thumb_ly
        && observed.sThumbRX == expected.thumb_rx
        && observed.sThumbRY == expected.thumb_ry
    {
        let mut bytes = [0; 16];
        bytes[..2].copy_from_slice(&observed.wButtons.to_le_bytes());
        bytes[2] = observed.bLeftTrigger;
        bytes[3] = observed.bRightTrigger;
        for (i, v) in [
            observed.sThumbLX,
            observed.sThumbLY,
            observed.sThumbRX,
            observed.sThumbRY,
        ]
        .into_iter()
        .enumerate()
        {
            bytes[4 + 2 * i..6 + 2 * i].copy_from_slice(&v.to_le_bytes());
        }
        bytes[12..].copy_from_slice(&state.dwPacketNumber.to_le_bytes());
        Ok(Observation::Match(bytes))
    } else {
        if observed.wButtons == 0
            && observed.bLeftTrigger == 0
            && observed.bRightTrigger == 0
            && [
                observed.sThumbLX,
                observed.sThumbLY,
                observed.sThumbRX,
                observed.sThumbRY,
            ] == ENUMERATION
        {
            Ok(Observation::Enumeration)
        } else {
            Ok(Observation::Mismatch)
        }
    }
}

// Auto-reset, unnamed, non-inheritable. The owned handle lives until the last
// worker has left the mailbox. No driver or pipe calls occur under its lock.
use std::{
    io,
    os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle},
};
use windows_sys::Win32::System::Threading::{CreateEventW, SetEvent, WaitForSingleObject};
pub struct Signal(OwnedHandle);
impl Signal {
    pub fn new() -> io::Result<Self> {
        // SAFETY: default security, unnamed object. Take ownership exactly once.
        let h = unsafe { CreateEventW(std::ptr::null(), 0, 0, std::ptr::null()) };
        if h.is_null() {
            return Err(io::Error::last_os_error());
        }
        Ok(Self(unsafe { OwnedHandle::from_raw_handle(h) }))
    }
    pub fn notify(&self) -> io::Result<()> {
        // SAFETY: shared borrow keeps the handle open for the call.
        if unsafe { SetEvent(self.0.as_raw_handle()) } == 0 {
            return Err(io::Error::last_os_error());
        }
        Ok(())
    }
    pub fn wait(&self, ms: u32) -> io::Result<bool> {
        // SAFETY: the handle cannot close while borrowed.
        match unsafe { WaitForSingleObject(self.0.as_raw_handle(), ms) } {
            0 => Ok(true),
            258 => Ok(false),
            _ => Err(io::Error::last_os_error()),
        }
    }
}

pub fn clock() -> (i64, i64) {
    use windows_sys::Win32::System::Performance::{
        QueryPerformanceCounter, QueryPerformanceFrequency,
    };
    let (mut count, mut freq) = (0, 0);
    // SAFETY: both outputs are stack-local signed LARGE_INTEGER values.
    unsafe {
        assert!(
            QueryPerformanceFrequency(&mut freq) != 0
                && freq > 0
                && QueryPerformanceCounter(&mut count) != 0
        );
    }
    (
        (i128::from(count) * 1000000 / i128::from(freq)) as i64,
        freq,
    )
}
pub(crate) fn open_pipe(name: &str, owner: u32) -> io::Result<Pipe> {
    use std::os::windows::fs::OpenOptionsExt;
    use windows_sys::Win32::System::Pipes::GetNamedPipeServerProcessId;
    let f = std::fs::OpenOptions::new()
        .read(true)
        .write(true)
        .security_qos_flags(0)
        .custom_flags(windows_sys::Win32::Storage::FileSystem::FILE_FLAG_OVERLAPPED)
        .open(format!(r"\\.\pipe\{name}"))?;
    let mut pid = 0;
    // SAFETY: file lives throughout the call and pid is writable.
    if unsafe { GetNamedPipeServerProcessId(f.as_raw_handle(), &mut pid) } == 0 || pid != owner {
        return Err(io::ErrorKind::PermissionDenied.into());
    }
    Pipe::new(f)
}

// Match UsbReceiverBinding.Configure before bind. IP_UNICAST_IF is network
// order. IFLIST indices are native order. IPv6 uses explicit scope IDs.
pub(crate) fn bind_interface(
    tcp: &socket2::Socket,
    udp: &socket2::Socket,
    index: u32,
) -> io::Result<()> {
    pin_stream(tcp, index)?;
    for (opt, value) in [(31, index.to_be()), (28, 1), (29, index)] {
        set_ipv4(udp, opt, value)?;
    }
    Ok(())
}
pub fn pin_stream(socket: &impl std::os::windows::io::AsRawSocket, index: u32) -> io::Result<()> {
    set_ipv4(socket, 31, index.to_be())
}
fn set_ipv4(
    socket: &impl std::os::windows::io::AsRawSocket,
    opt: i32,
    value: u32,
) -> io::Result<()> {
    use windows_sys::Win32::Networking::WinSock::{setsockopt, WSAGetLastError, IPPROTO_IP};
    // SAFETY: borrowed socket and four readable bytes live through setsockopt.
    if unsafe {
        setsockopt(
            socket.as_raw_socket() as usize,
            IPPROTO_IP,
            opt,
            value.to_ne_bytes().as_ptr(),
            4,
        )
    } != 0
    {
        // SAFETY: retrieve calling thread's Winsock error immediately.
        return Err(io::Error::from_raw_os_error(unsafe { WSAGetLastError() }));
    }
    Ok(())
}

// Contain the Host before sending any input. This handle is not inherited.
pub(crate) fn contain(child: &std::process::Child) -> io::Result<OwnedHandle> {
    use windows_sys::Win32::System::JobObjects::*;
    // SAFETY: no name, default security, return checked before ownership.
    let raw = unsafe { CreateJobObjectW(std::ptr::null(), std::ptr::null()) };
    if raw.is_null() {
        return Err(io::Error::last_os_error());
    }
    // SAFETY: exclusive ownership of the new job.
    let job = unsafe { OwnedHandle::from_raw_handle(raw) };
    // SAFETY: plain data, the Windows API specifies zero for unused limits.
    let mut limits: JOBOBJECT_EXTENDED_LIMIT_INFORMATION = unsafe { std::mem::zeroed() };
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
    // SAFETY: both handles and the input struct live throughout these calls.
    if unsafe {
        SetInformationJobObject(
            raw,
            JobObjectExtendedLimitInformation,
            std::ptr::from_ref(&limits).cast(),
            std::mem::size_of_val(&limits) as u32,
        ) == 0
            || AssignProcessToJobObject(raw, child.as_raw_handle()) == 0
    } {
        return Err(io::Error::last_os_error());
    }
    Ok(job)
}

// Synchronous file objects serialize reads and writes even when duplicated.
// Issue overlapped operations with a separate reusable event per direction.
// Each worker blocks only on its own completion. Host exit breaks the pipe.
pub struct Pipe {
    file: std::fs::File,
    event: OwnedHandle,
}
enum Buffer<'a> {
    Read(&'a mut [u8]),
    Write(&'a [u8]),
}
impl Pipe {
    fn new(file: std::fs::File) -> io::Result<Self> {
        // SAFETY: default security, unnamed manual-reset event owned by one worker.
        let raw = unsafe { CreateEventW(std::ptr::null(), 1, 0, std::ptr::null()) };
        if raw.is_null() {
            return Err(io::Error::last_os_error());
        }
        // SAFETY: take ownership of the fresh handle exactly once.
        Ok(Self {
            file,
            event: unsafe { OwnedHandle::from_raw_handle(raw) },
        })
    }
    pub fn try_clone(&self) -> io::Result<Self> {
        Self::new(self.file.try_clone()?)
    }
    fn transfer(&mut self, buffer: Buffer<'_>) -> io::Result<usize> {
        use windows_sys::Win32::{
            Foundation::{GetLastError, ERROR_IO_PENDING},
            Storage::FileSystem::{ReadFile, WriteFile},
            System::IO::{GetOverlappedResult, OVERLAPPED},
        };
        let file = self.file.as_raw_handle();
        // SAFETY: Windows requires all unused fields to be zero. The API
        // resets hEvent before queuing each operation. No early return while
        // pending, so both stack storage and the borrowed buffer stay live.
        unsafe {
            let mut op: OVERLAPPED = std::mem::zeroed();
            op.hEvent = self.event.as_raw_handle();
            let mut n = 0;
            let ok = match buffer {
                Buffer::Read(b) => ReadFile(
                    file,
                    b.as_mut_ptr(),
                    b.len().min(u32::MAX as usize) as u32,
                    std::ptr::null_mut(),
                    &mut op,
                ),
                Buffer::Write(b) => WriteFile(
                    file,
                    b.as_ptr(),
                    b.len().min(u32::MAX as usize) as u32,
                    std::ptr::null_mut(),
                    &mut op,
                ),
            };
            if ok == 0 {
                let err = GetLastError();
                if err != ERROR_IO_PENDING {
                    return Err(io::Error::from_raw_os_error(err as i32));
                }
            }
            if GetOverlappedResult(file, &op, &mut n, 1) == 0 {
                return Err(io::Error::last_os_error());
            }
            Ok(n as usize)
        }
    }
}
impl io::Read for Pipe {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        self.transfer(Buffer::Read(buf))
    }
}
impl io::Write for Pipe {
    fn write(&mut self, buf: &[u8]) -> io::Result<usize> {
        self.transfer(Buffer::Write(buf))
    }
    fn flush(&mut self) -> io::Result<()> {
        Ok(())
    }
}

// Only the supervisor creates this mapping. Reject name collisions before spawn.
pub struct StatusView {
    _owner: OwnedHandle,
    base: usize,
}
impl StatusView {
    pub fn create(instance: &str) -> io::Result<Self> {
        use windows_sys::Win32::{
            Foundation::{GetLastError, ERROR_ALREADY_EXISTS, INVALID_HANDLE_VALUE},
            System::Memory::*,
        };
        let name: Vec<_> = format!("Local\\{instance}-completed-status-v2\0")
            .encode_utf16()
            .collect();
        // SAFETY: page-file mapping with default security and a live terminated name.
        let handle = unsafe {
            CreateFileMappingW(
                INVALID_HANDLE_VALUE,
                std::ptr::null(),
                PAGE_READWRITE,
                0,
                88,
                name.as_ptr(),
            )
        };
        // SAFETY: capture immediately, before any further Win32 call.
        let error = unsafe { GetLastError() };
        if handle.is_null() {
            return Err(io::Error::from_raw_os_error(error as i32));
        }
        // SAFETY: successful creation returned one owned reference.
        let owner = unsafe { OwnedHandle::from_raw_handle(handle) };
        if error == ERROR_ALREADY_EXISTS {
            return Err(io::ErrorKind::AlreadyExists.into());
        }
        // SAFETY: full read-only view of our 88-byte mapping, owned until Drop.
        let view = unsafe { MapViewOfFile(handle, FILE_MAP_READ, 0, 0, 88) };
        if view.Value.is_null() {
            return Err(io::Error::last_os_error());
        }
        Ok(Self {
            _owner: owner,
            base: view.Value as usize,
        })
    }
    pub fn snapshot(&self, freq: i64) -> io::Result<Option<crate::status::Snapshot>> {
        crate::status::read(
            |i| {
                assert!(i < 22);
                // SAFETY: page-aligned shared mapping. Read individual aligned words
                // without references to externally mutable memory, bracketed by revisions.
                unsafe { std::ptr::read_volatile((self.base as *const u32).add(i)) }
            },
            freq,
        )
    }
}
impl Drop for StatusView {
    fn drop(&mut self) {
        use windows_sys::Win32::System::Memory::*;
        // SAFETY: this view was mapped exactly once and is no longer borrowed.
        unsafe {
            UnmapViewOfFile(MEMORY_MAPPED_VIEW_ADDRESS {
                Value: self.base as *mut _,
            });
        }
    }
}

// The UI process owns the installation lease. A crashed owner must also
// retire an idle listener blocked in accept, before another installation opens.
pub fn watch_supervisor(pid: u32) -> io::Result<()> {
    use windows_sys::Win32::System::Threading::{OpenProcess, PROCESS_SYNCHRONIZE};
    // SAFETY: request wait rights only, never inherit the handle.
    let raw = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, 0, pid) };
    if raw.is_null() {
        return Err(io::Error::last_os_error());
    }
    // SAFETY: the successful OpenProcess result is uniquely owned here.
    let owner = unsafe { OwnedHandle::from_raw_handle(raw) };
    std::thread::Builder::new()
        .name("owner".into())
        .spawn(move || {
            // SAFETY: handle remains live for the entire blocking wait.
            unsafe {
                WaitForSingleObject(owner.as_raw_handle(), u32::MAX);
            }
            // Never retain a private signing identity after parent exit or wait failure.
            std::process::exit(1);
        })?;
    Ok(())
}

// Prepare once. Older Windows builds can fall back to timed event waits.
pub(crate) struct DeadlineTimer(Option<OwnedHandle>);
impl DeadlineTimer {
    pub fn new() -> Self {
        use windows_sys::Win32::System::Threading::*;
        // SAFETY: unnamed, non-inheritable synchronization timer.
        let h = unsafe {
            CreateWaitableTimerExW(
                std::ptr::null(),
                std::ptr::null(),
                CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                TIMER_ALL_ACCESS,
            )
        };
        // SAFETY: successful creation transfers exactly one handle.
        Self((!h.is_null()).then(|| unsafe { OwnedHandle::from_raw_handle(h) }))
    }
    pub fn wait(&self, signal: &Signal, us: i64) -> io::Result<bool> {
        use windows_sys::Win32::System::Threading::*;
        let Some(handle) = &self.0 else {
            return Ok(false);
        };
        let handles = [signal.0.as_raw_handle(), handle.as_raw_handle()];
        let due = -10 * us;
        // SAFETY: both handles are borrowed throughout this wait. The relative
        // due time is copied by the system. No callback or context is retained.
        unsafe {
            if SetWaitableTimer(handles[1], &due, 0, None, std::ptr::null(), 0) == 0 {
                return Ok(false);
            }
            match WaitForMultipleObjects(2, handles.as_ptr(), 0, INFINITE) {
                0 | 1 => Ok(true),
                _ => Err(io::Error::last_os_error()),
            }
        }
    }
}

// Takes an already attached, independently identified target. The pinned
// vigem-client target owns one reusable event for its entire lifetime.
pub struct VerifiedTarget {
    target: Xbox360Wired<Client>,
    slot: u32,
    observed: [u8; 16],
    timing: bool,
    stamps: (i64, i64, i64),
}
impl VerifiedTarget {
    pub fn prepared(mut target: Xbox360Wired<Client>, slot: u32) -> io::Result<Self> {
        if slot >= 4 || target.get_user_index().ok() != Some(slot) {
            return Err(io::ErrorKind::InvalidInput.into());
        }
        // Same startup-only XUSB cache alignment as C# ControllerStartup.
        // The Receiver independently enforces its five-second startup deadline.
        let neutral = XGamepad::default();
        let update_error = |_| io::Error::other("ViGEm startup failed");
        startup_marker(55)?;
        target.update(&neutral).map_err(update_error)?;
        startup_marker(56)?;
        let start = std::time::Instant::now();
        let mut previous = false;
        let mut aligned = false;
        loop {
            let observation = observe(&neutral, Some(slot)).map_err(update_error)?;
            if let Observation::Match(observed) = observation {
                if target.get_user_index().ok() != Some(slot) {
                    return Err(io::ErrorKind::InvalidInput.into());
                }
                return Ok(Self {
                    target,
                    slot,
                    observed,
                    timing: std::env::var_os("DRIVEBENCH_HOST_TIMING").is_some(),
                    stamps: (0, 0, 0),
                });
            }
            if start.elapsed() >= std::time::Duration::from_secs(5) {
                return Err(if matches!(observation, Observation::Unavailable) {
                    io::ErrorKind::NotConnected
                } else {
                    io::ErrorKind::InvalidData
                }
                .into());
            }
            let enumeration = matches!(observation, Observation::Enumeration);
            if enumeration && previous && !aligned {
                if target.get_user_index().ok() != Some(slot) {
                    return Err(io::ErrorKind::InvalidInput.into());
                }
                aligned = true;
                let pose = XGamepad {
                    thumb_lx: ENUMERATION[0],
                    thumb_ly: ENUMERATION[1],
                    thumb_rx: ENUMERATION[2],
                    thumb_ry: ENUMERATION[3],
                    ..Default::default()
                };
                let mirror = target.update(&pose);
                target.update(&neutral).map_err(update_error)?;
                mirror.map_err(update_error)?;
            }
            previous = enumeration;
            std::thread::sleep(std::time::Duration::from_millis(20));
        }
    }
}
impl crate::controller::Backend for VerifiedTarget {
    fn detach(&mut self) -> io::Result<()> {
        self.target.unplug().map_err(|_| io::Error::other("ViGEm detach failed"))
    }
    fn submit_times(&self) -> (i64, i64, i64) {
        self.stamps
    }
    fn observation(&self) -> [u8; 16] {
        self.observed
    }
    fn real(&self) -> bool {
        true
    }
    fn submit(&mut self, r: crate::controller::Report) -> io::Result<()> {
        let expected = XGamepad {
            buttons: vigem_client::XButtons { raw: r.buttons },
            left_trigger: r.axes[2],
            right_trigger: r.axes[3],
            thumb_lx: i16::from_le_bytes([r.axes[0], r.axes[1]]),
            ..Default::default()
        };
        let result = if self.timing {
            let enter = clock().0;
            self.target
                .update(&expected)
                .map_err(|_| io::Error::other("ViGEm submission failed"))?;
            let returned = clock().0;
            self.stamps = (enter, returned, clock().0);
            observe(&expected, Some(self.slot))
        } else {
            submit(&mut self.target, &expected, Some(self.slot))
        };
        match result {
            Ok(Observation::Match(bytes)) => {
                self.observed = bytes;
                Ok(())
            }
            Ok(Observation::Mismatch | Observation::Enumeration) => {
                Err(io::ErrorKind::InvalidData.into())
            }
            Ok(Observation::Unavailable) => Err(io::ErrorKind::NotConnected.into()),
            Err(_) => Err(io::Error::other("ViGEm submission failed")),
        }
    }
}

// Private startup prelude only. No marker writes during driving.
fn startup_marker(code: u8) -> io::Result<()> {
    use std::io::Write;
    let mut out = io::stdout().lock();
    out.write_all(&[code])?;
    out.flush()
}

// Small, non-sensitive child exit codes. Drop the target before returning
// to main, including when startup or continuous verification fails.
pub fn serve_target() -> Result<(), i32> {
    startup_marker(51).map_err(|_| 42)?;
    let mut target = Xbox360Wired::try_new(
        Client::connect().map_err(|_| 41)?,
        vigem_client::TargetId::XBOX360_WIRED,
    ).map_err(|_| 42)?;
    startup_marker(52).map_err(|_| 42)?;
    target.plugin().map_err(|_| 42)?;
    startup_marker(53).map_err(|_| 42)?;
    target.wait_ready().map_err(|_| 42)?;
    startup_marker(54).map_err(|_| 42)?;
    // Boot notification can precede XUSB LED assignment. Never guess a slot.
    // The supervising process still enforces the overall startup deadline.
    let start = std::time::Instant::now();
    let slot = loop {
        match target.get_user_index() {
            Ok(slot @ 0..=3) => break slot,
            Err(vigem_client::Error::UserIndexOutOfRange)
                if start.elapsed() < std::time::Duration::from_secs(5) =>
            {
                std::thread::sleep(std::time::Duration::from_millis(20))
            }
            _ => return Err(43),
        }
    };
    let backend = VerifiedTarget::prepared(target, slot).map_err(backend_failure)?;
    startup_marker(57).map_err(|_| 42)?;
    crate::controller::serve(backend).map_err(backend_failure)
}
fn backend_failure(e: io::Error) -> i32 {
    match e.kind() {
        io::ErrorKind::NotConnected => 44,
        io::ErrorKind::InvalidData => 45,
        _ => 42,
    }
}

// Sample only at session boundaries. No timer, ETW provider or process enumeration.
pub(crate) fn current_cpu_us() -> Option<u64> {
    // SAFETY: current process pseudo-handle requires no close.
    process_cpu_us(unsafe { windows_sys::Win32::System::Threading::GetCurrentProcess() })
}
pub(crate) fn child_cpu_us(child: &std::process::Child) -> Option<u64> {
    use std::os::windows::io::AsRawHandle;
    process_cpu_us(child.as_raw_handle())
}
fn process_cpu_us(handle: windows_sys::Win32::Foundation::HANDLE) -> Option<u64> {
    use windows_sys::Win32::{Foundation::FILETIME, System::Threading::GetProcessTimes};
    let mut created = FILETIME {
        dwLowDateTime: 0,
        dwHighDateTime: 0,
    };
    let (mut exit, mut kernel, mut user) = (created, created, created);
    // SAFETY: caller keeps the handle alive. All four output buffers are distinct.
    if unsafe { GetProcessTimes(handle, &mut created, &mut exit, &mut kernel, &mut user) } == 0 {
        return None;
    }
    let ticks = |t: FILETIME| (u64::from(t.dwHighDateTime) << 32) | u64::from(t.dwLowDateTime);
    Some((ticks(kernel) + ticks(user)) / 10)
}
