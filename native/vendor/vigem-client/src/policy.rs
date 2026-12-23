// DriveBench's synchronous owner keeps the stack OVERLAPPED and both
// buffers alive until a pending request reaches completion.
#[inline]
pub fn complete(
    immediate: Result<(), u32>,
    wait: impl FnOnce() -> Result<(), u32>,
) -> Result<(), u32> {
    const ERROR_IO_PENDING: u32 = 997;
    match immediate {
        Err(ERROR_IO_PENDING) => wait(),
        result => result,
    }
}

// Bus serials are independent of XInput player indices. Some driver
// versions return generic errors for occupied serials. Bound the scan
// even for ambiguous failures and preserve the actual final error.
pub fn attach(mut attempt: impl FnMut(u32) -> Result<(), u32>) -> Result<u32, u32> {
    const ACCESS_DENIED: u32 = 5;
    const INVALID_HANDLE: u32 = 6;
    const OPERATION_ABORTED: u32 = 995;
    const DEVICE_NOT_CONNECTED: u32 = 1167;
    let mut serial = 1;
    loop {
        match attempt(serial) {
            Ok(()) => return Ok(serial),
            Err(e @ (ACCESS_DENIED | INVALID_HANDLE | OPERATION_ABORTED | DEVICE_NOT_CONNECTED)) => {
                return Err(e);
            }
            Err(e) if serial == 32 => return Err(e),
            Err(_) => serial += 1,
        }
    }
}
