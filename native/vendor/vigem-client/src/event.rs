use std::ptr;
use winapi::um::handleapi::*;
use winapi::um::synchapi::*;
use winapi::shared::ntdef::HANDLE;

#[repr(transparent)]
pub struct Event {
    pub(crate) handle: HANDLE,
}
impl Event {
    #[inline]
    pub fn new(manual_reset: bool, initial_state: bool) -> Result<Event, u32> {
        unsafe {
            let handle = CreateEventW(ptr::null_mut(), manual_reset as i32, initial_state as i32, ptr::null());
            if handle.is_null() { return Err(winapi::um::errhandlingapi::GetLastError()); }
            Ok(Event { handle })
        }
    }
}

impl Drop for Event {
    #[inline]
    fn drop(&mut self) {
        unsafe { CloseHandle(self.handle) };
    }
}
