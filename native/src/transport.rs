use socket2::{Domain, Socket, Type};
use std::{
    io,
    net::{IpAddr, SocketAddr, TcpListener, UdpSocket},
};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Binding {
    pub local: SocketAddr,
    pub prefix: u8,
    pub usb_index: Option<u32>,
}
impl Binding {
    fn valid(self) -> bool {
        if self.local.ip().is_unspecified()
            || self.local.ip().is_multicast()
            || self.usb_index == Some(0)
        {
            return false;
        }
        match self.local {
            SocketAddr::V4(_) => {
                (1..=if self.usb_index.is_some() { 30 } else { 32 }).contains(&self.prefix)
            }
            SocketAddr::V6(v) => {
                v.ip().is_unicast_link_local() && self.usb_index == Some(v.scope_id())
            }
        }
    }
    pub fn allows(self, peer: SocketAddr) -> bool {
        if !self.valid() || peer.ip().is_unspecified() || peer.ip().is_multicast() {
            return false;
        }
        match (self.local, peer) {
            (SocketAddr::V6(a), SocketAddr::V6(b)) => {
                b.ip().is_unicast_link_local() && a.scope_id() == b.scope_id()
            }
            (SocketAddr::V4(a), SocketAddr::V4(b)) => {
                (u32::from(*a.ip()) ^ u32::from(*b.ip())) >> (32 - self.prefix) == 0
            }
            _ => false,
        }
    }
    pub fn bind(self, input_port: u16) -> io::Result<(TcpListener, UdpSocket)> {
        if !self.valid() {
            return Err(io::ErrorKind::InvalidInput.into());
        }
        let domain = Domain::for_address(self.local);
        let tcp = Socket::new(domain, Type::STREAM, None)?;
        let udp = Socket::new(domain, Type::DGRAM, None)?;
        if let (IpAddr::V4(_), Some(index)) = (self.local.ip(), self.usb_index) {
            #[cfg(windows)]
            crate::windows::bind_interface(&tcp, &udp, index)?;
            #[cfg(not(windows))]
            {
                let _ = index;
                return Err(io::ErrorKind::Unsupported.into());
            }
        }
        tcp.bind(&self.local.into())?;
        udp.set_recv_buffer_size(16384)?;
        let mut input = self.local;
        input.set_port(input_port);
        udp.bind(&input.into())?;
        tcp.listen(2)?;
        Ok((tcp.into(), udp.into()))
    }
}
