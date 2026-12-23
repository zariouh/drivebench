//! DriveBench Windows X360 subset of vigem-client 0.1.4. See PATCHES.md.
mod policy;
mod bus;
mod event;
mod error;
mod client;
mod x360;


use self::event::*;
pub use self::error::Error;
pub use self::client::*;
pub use self::x360::*;


/// Vendor and product ids.
#[derive(Copy, Clone, Debug, Default, Eq, PartialEq, Hash)]
#[repr(C)]
pub struct TargetId {
    pub vendor: u16,
    pub product: u16,
}
impl TargetId {
    /// Default vender and product ids for a wired Xbox360 target.
    pub const XBOX360_WIRED: TargetId = TargetId { vendor: 0x045E, product: 0x028E };
}
