use std::borrow::Borrow;
use winapi::shared::winerror;
use crate::*;

/// XInput compatible button flags.
#[derive(Copy, Clone, Debug, Default, Eq, PartialEq, Hash)]
#[repr(transparent)]
pub struct XButtons {
    pub raw: u16,
}

#[derive(Copy, Clone, Debug, Default, Eq, PartialEq, Hash)]
#[repr(C)]
pub struct XGamepad {
    pub buttons: XButtons,
    pub left_trigger: u8,
    pub right_trigger: u8,
    pub thumb_lx: i16,
    pub thumb_ly: i16,
    pub thumb_rx: i16,
    pub thumb_ry: i16,
}

/// A virtual Microsoft Xbox 360 Controller (wired).
pub struct Xbox360Wired<CL: Borrow<Client>> {
    client: CL,
    event: Event,
    serial_no: u32,
    id: TargetId,
}

impl<CL: Borrow<Client>> Xbox360Wired<CL> {
    /// Creates a new instance.
    #[inline]
    pub fn try_new(client: CL, id: TargetId) -> Result<Self, Error> {
        let event = Event::new(false, false)?;
        Ok(Xbox360Wired { client, event, serial_no: 0, id })
    }

    /// Returns if the controller is plugged in.
    #[inline]
    pub fn is_attached(&self) -> bool {
        self.serial_no != 0
    }

    /// Plugs the controller in.
    #[inline(never)]
    pub fn plugin(&mut self) -> Result<(), Error> {
        if self.is_attached() {
            return Err(Error::AlreadyConnected);
        }

        let mut plugin = bus::PluginTarget::x360_wired(1, self.id.vendor, self.id.product);
        let device = self.client.borrow().device;

        self.serial_no = policy::attach(|serial| {
            plugin.SerialNo = serial;
            // SAFETY: exclusive target owns the event and borrows a live client.
            unsafe { plugin.ioctl(device, self.event.handle) }
        })?;
        Ok(())
    }

    /// Unplugs the controller.
    #[inline(never)]
    pub fn unplug(&mut self) -> Result<(), Error> {
        if !self.is_attached() {
            return Err(Error::NotPluggedIn);
        }

        unsafe {
            let mut unplug = bus::UnplugTarget::new(self.serial_no);
            let device = self.client.borrow().device;
            unplug.ioctl(device, self.event.handle)?;
        }

        self.serial_no = 0;
        Ok(())
    }

    /// Waits until the virtual controller is ready.
    ///
    /// Any updates submitted before the virtual controller is ready may return an error.
    #[inline(never)]
    pub fn wait_ready(&mut self) -> Result<(), Error> {
        if !self.is_attached() {
            return Err(Error::NotPluggedIn);
        }

        unsafe {
            let mut wait = bus::WaitDeviceReady::new(self.serial_no);
            let device = self.client.borrow().device;
            wait.ioctl(device, self.event.handle)?;
        }

        Ok(())
    }

    /// Gets the user index of the device in XInput.
    #[inline(never)]
    pub fn get_user_index(&mut self) -> Result<u32, Error> {
        if !self.is_attached() {
            return Err(Error::NotPluggedIn);
        }

        let user_index = unsafe {
            let mut gui = bus::XUsbGetUserIndex::new(self.serial_no);
            let device = self.client.borrow().device;
            match gui.ioctl(device, self.event.handle) {
                Ok(()) => (),
                // Err(winerror::ERROR_ACCESS_DENIED) => return Err(Error::InvalidTarget),
                Err(winerror::ERROR_INVALID_DEVICE_OBJECT_PARAMETER) => return Err(Error::UserIndexOutOfRange),
                Err(err) => return Err(Error::WinError(err)),
            }

            gui.UserIndex
        };

        Ok(user_index)
    }

    /// Updates the virtual controller state.
    #[inline(never)]
    pub fn update(&mut self, gamepad: &XGamepad) -> Result<(), Error> {
        if !self.is_attached() {
            return Err(Error::NotPluggedIn);
        }

        unsafe {
            let mut xsr = bus::XUsbSubmitReport::new(self.serial_no, *gamepad);
            let device = self.client.borrow().device;
            match xsr.ioctl(device, self.event.handle) {
                Ok(()) => Ok(()),
                Err(winerror::ERROR_DEV_NOT_EXIST) => Err(Error::TargetNotReady),
                Err(err) => Err(Error::WinError(err)),
            }
        }
    }

}

impl<CL: Borrow<Client>> Drop for Xbox360Wired<CL> {
    #[inline]
    fn drop(&mut self) {
        let _ = self.unplug();
    }
}
