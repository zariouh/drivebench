#![allow(non_snake_case)]

use std::{mem, ptr};

use winapi::um::ioapiset::*;
use winapi::um::minwinbase::*;

use winapi::um::errhandlingapi::*;
use winapi::shared::winerror;
use winapi::shared::ntdef::HANDLE;
use winapi::shared::guiddef::GUID;

pub static GUID_DEVINTERFACE: GUID = GUID {
    Data1: 0x96E42B22, Data2: 0xF5E9, Data3: 0x42F8,
    Data4: [0xB0, 0x43, 0xED, 0x0F, 0x93, 0x2F, 0x01, 0x4F],
};

// IO control codes
// const IOCTL_BASE: u32 = 0x801;
pub const IOCTL_PLUGIN_TARGET: u32 = 0x2AA004; //IOCTL_BASE + 0x000;
pub const IOCTL_UNPLUG_TARGET: u32 = 0x2AA008; //IOCTL_BASE + 0x001;
pub const IOCTL_CHECK_VERSION: u32 = 0x2AA00C; //IOCTL_BASE + 0x002;
pub const IOCTL_WAIT_DEVICE_READY: u32 = 0x2AA010; //IOCTL_BASE + 0x003;
pub const IOCTL_XUSB_SUBMIT_REPORT: u32 = 0x2AA808; //IOCTL_BASE + 0x201;
pub const IOCTL_XUSB_GET_USER_INDEX: u32 = 0x2AE81C; //IOCTL_BASE + 0x206;

#[repr(C)]
pub struct CheckVersion {
    pub Size: u32,
    pub Version: u32,
}
impl CheckVersion {
    pub const COMMON: u32 = 0x0001;
    #[inline]
    pub const fn common() -> CheckVersion {
        CheckVersion {
            Size: mem::size_of::<CheckVersion>() as u32,
            Version: Self::COMMON,
        }
    }
    #[inline]
    pub unsafe fn ioctl(&mut self, device: HANDLE, event: HANDLE) -> Result<(), u32> {
        call(device, event, IOCTL_CHECK_VERSION, self, false)
    }
}

pub const TARGET_TYPE_XBOX360_WIRED: i32 = 0;


#[repr(C)]
pub struct PluginTarget {
    pub Size: u32,
    pub SerialNo: u32,
    pub TargetType: i32,
    pub VendorId: u16,
    pub ProductId: u16,
}
impl PluginTarget {
    #[inline]
    pub const fn new(serial_no: u32, target_type: i32, vendor_id: u16, product_id: u16) -> PluginTarget {
        PluginTarget {
            Size: mem::size_of::<PluginTarget>() as u32,
            SerialNo: serial_no,
            TargetType: target_type,
            VendorId: vendor_id,
            ProductId: product_id,
        }
    }
    #[inline]
    pub const fn x360_wired(serial_no: u32, vendor_id: u16, product_id: u16) -> PluginTarget {
        PluginTarget::new(serial_no, TARGET_TYPE_XBOX360_WIRED, vendor_id, product_id)
    }
    #[inline]
    pub unsafe fn ioctl(&mut self, device: HANDLE, event: HANDLE) -> Result<(), u32> {
        call(device, event, IOCTL_PLUGIN_TARGET, self, false)
    }
}

#[repr(C)]
pub struct WaitDeviceReady {
    pub Size: u32,
    pub SerialNo: u32,
}
impl WaitDeviceReady {
    #[inline]
    pub const fn new(serial_no: u32) -> WaitDeviceReady {
        WaitDeviceReady {
            Size: mem::size_of::<WaitDeviceReady>() as u32,
            SerialNo: serial_no,
        }
    }
    #[inline]
    pub unsafe fn ioctl(&mut self, device: HANDLE, event: HANDLE) -> Result<(), u32> {
        match call(device, event, IOCTL_WAIT_DEVICE_READY, self, false) {
                // Pre-1.17 drivers do not implement this request.
                Err(winerror::ERROR_INVALID_PARAMETER) => Ok(()),
                result => result,
            }
    }
}

#[repr(C)]
pub struct UnplugTarget {
    pub Size: u32,
    pub SerialNo: u32,
}
impl UnplugTarget {
    #[inline]
    pub const fn new(serial_no: u32) -> UnplugTarget {
        UnplugTarget {
            Size: mem::size_of::<UnplugTarget>() as u32,
            SerialNo: serial_no,
        }
    }
    #[inline]
    pub unsafe fn ioctl(&mut self, device: HANDLE, event: HANDLE) -> Result<(), u32> {
        call(device, event, IOCTL_UNPLUG_TARGET, self, false)
    }
}

#[repr(C)]
pub struct XUsbSubmitReport {
    pub Size: u32,
    pub SerialNo: u32,
    pub Report: crate::XGamepad,
}
impl XUsbSubmitReport {
    #[inline]
    pub const fn new(serial_no: u32, report: crate::XGamepad) -> XUsbSubmitReport {
        XUsbSubmitReport {
            Size: mem::size_of::<XUsbSubmitReport>() as u32,
            SerialNo: serial_no,
            Report: report,
        }
    }
    #[inline]
    pub unsafe fn ioctl(&mut self, device: HANDLE, event: HANDLE) -> Result<(), u32> {
        call(device, event, IOCTL_XUSB_SUBMIT_REPORT, self, false)
    }
}

#[repr(C)]
pub struct XUsbGetUserIndex {
    pub Size: u32,
    pub SerialNo: u32,
    pub UserIndex: u32,
}
impl XUsbGetUserIndex {
    #[inline]
    pub const fn new(serial_no: u32) -> XUsbGetUserIndex {
        XUsbGetUserIndex {
            Size: mem::size_of::<XUsbGetUserIndex>() as u32,
            SerialNo: serial_no,
            UserIndex: 0,
        }
    }
    #[inline]
    pub unsafe fn ioctl(&mut self, device: HANDLE, event: HANDLE) -> Result<(), u32> {
        call(device, event, IOCTL_XUSB_GET_USER_INDEX, self, true)
    }
}

// SAFETY: callers supply the matching repr(C) request and a live,
// exclusively used event. Only the user-index ioctl has an output buffer.
// All paths finish the operation before the request or OVERLAPPED can drop.
unsafe fn call<T>(
    device: HANDLE, event: HANDLE, code: u32, request: &mut T, output: bool,
) -> Result<(), u32> {
    let mut transferred = 0;
    let mut op: OVERLAPPED = mem::zeroed();
    op.hEvent = event;
    let len = mem::size_of::<T>() as u32;
    let data = request as *mut T as *mut _;
    let ok = DeviceIoControl(
        device, code, data, len,
        if output { data } else { ptr::null_mut() },
        if output { len } else { 0 },
        &mut transferred, &mut op,
    );
    let immediate = if ok != 0 { Ok(()) } else { Err(GetLastError()) };
    crate::policy::complete(immediate, || {
        if GetOverlappedResult(device, &mut op, &mut transferred, 1) == 0 {
            Err(GetLastError())
        } else {
            Ok(())
        }
    })
}

// Wire sizes for the supported ViGEmBus X360 operations.
const _: () = {
    assert!(mem::size_of::<CheckVersion>() == 8);
    assert!(mem::size_of::<PluginTarget>() == 16);
    assert!(mem::size_of::<WaitDeviceReady>() == 8);
    assert!(mem::size_of::<UnplugTarget>() == 8);
    assert!(mem::size_of::<XUsbSubmitReport>() == 20);
    assert!(mem::size_of::<XUsbGetUserIndex>() == 12);
};
