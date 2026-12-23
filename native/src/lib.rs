#![deny(unsafe_code)]
use hmac::{Hmac, Mac};
use sha2::Sha256;
type Auth = Hmac<Sha256>;
pub struct Decoder(Auth);
#[derive(Debug, Copy, Clone, PartialEq, Eq)]
pub struct Packet {
    pub version: u8,
    pub flags: u16,
    pub session: u64,
    pub seq: u64,
    pub sent: i64,
    pub sample: i64,
    pub epoch: u32,
    pub hint: u32,
    pub steer: i16,
    pub brake: u16,
    pub throttle: u16,
    pub sensor_age: u32,
    pub ui_age: u32,
    pub menu: i64,
    pub digital: Option<Digital>,
}
#[derive(Debug, Copy, Clone, PartialEq, Eq)]
pub struct Digital {
    pub held: u16,
    pub age: u16,
    pub generation: u32,
    pub taps: [u16; 14],
    pub contacts: [u32; 14],
}
impl Decoder {
    pub fn new(key: &[u8; 32]) -> Self {
        Self(Auth::new_from_slice(key).unwrap())
    }
    // Wire authenticity and shape only. Session authority is separate.
    pub fn decode(&self, b: &[u8]) -> Option<Packet> {
        let version = match b.len() {
            88 => 1,
            96 => 4,
            180 => 5,
            _ => return None,
        };
        if &b[..4] != b"DRC1" || b[4] != version || b[5] != 1 {
            return None;
        }
        let (data, tag) = b.split_at(b.len() - 16);
        let mut mac = self.0.clone();
        mac.update(data);
        mac.verify_truncated_left(tag).ok()?;
        macro_rules! read {
            ($ty:ty,$i:expr) => {
                <$ty>::from_le_bytes(b[$i..][..std::mem::size_of::<$ty>()].try_into().unwrap())
            };
        }
        let flags = read!(u16, 6);
        let hint = read!(u32, 44);
        if flags & !(if version == 1 { 191 } else { 255 }) != 0
            || hint != 0
                && (version == 1 || flags & 1 == 0 || !matches!(hint, 165 | 200 | 240 | 500))
            || b[50..56] != [0; 6]
            || b[68..72] != [0; 4]
        {
            return None;
        }
        let mut p = Packet {
            version,
            flags,
            session: read!(u64, 8),
            seq: read!(u64, 16),
            sent: read!(i64, 24),
            sample: read!(i64, 32),
            epoch: read!(u32, 40),
            hint,
            steer: read!(i16, 48),
            brake: read!(u16, 56),
            throttle: read!(u16, 58),
            sensor_age: read!(u32, 60),
            ui_age: read!(u32, 64),
            menu: if version == 4 { read!(i64, 72) } else { 0 },
            digital: None,
        };
        if p.seq == 0
            || p.seq > i64::MAX as u64
            || p.sample <= 0
            || p.sample > p.sent
            || p.steer == i16::MIN
            || p.menu < 0
            || p.menu > p.sent
            || p.menu != 0 && flags & 112 != 64
        {
            return None;
        }
        if flags & 128 != 0
            && (flags & 57 != 8 || p.steer != 0 || p.brake != 0 || p.throttle != 0 || p.menu != 0)
        {
            return None;
        }
        if version == 5 {
            let d = Digital {
                held: read!(u16, 72),
                age: read!(u16, 74),
                generation: read!(u32, 76),
                taps: std::array::from_fn(|i| read!(u16, 80 + 2 * i)),
                contacts: std::array::from_fn(|i| read!(u32, 108 + 4 * i)),
            };
            if d.held & 16 != 0 || d.age != 65535 && (d.age >= 50000 || i64::from(d.age) >= p.sent)
            {
                return None;
            }
            let mut active = d.held;
            for (i, &age) in d.taps.iter().enumerate() {
                let bit = 1u16 << if i < 10 { i } else { i + 2 };
                if d.held & bit != 0 && d.contacts[i] & 1 == 0 {
                    return None;
                }
                if age != 65535 {
                    if age >= 40000 || i64::from(age) >= p.sent || d.held & bit != 0 {
                        return None;
                    }
                    active |= bit;
                }
            }
            if active != 0
                && (active & !0xf3ff != 0
                    || active & 3 == 3
                    || active & 12 == 12
                    || d.age == 65535
                    || flags & 240 != 64
                    || flags & 1 == 0 && active != 16)
            {
                return None;
            }
            p.digital = Some(d)
        }
        Some(p)
    }
}
impl Packet {
    pub fn report(&self) -> (i16, u8, u8) {
        let axis = |x: u16| ((u32::from(x) + 128) / 257) as u8;
        (self.steer, axis(self.brake), axis(self.throttle))
    }
    // Call only with a live conservative lower clock bound, in microseconds.
    pub fn deadline(&self, now: i64, lower: i64) -> Option<i64> {
        let sent = self.sent.checked_add(lower)?;
        if !(0..=40000).contains(&now.checked_sub(sent)?) {
            return None;
        }
        let age = if self.flags & 8 != 0 {
            self.sensor_age.max(self.ui_age)
        } else {
            self.ui_age
        };
        let source = self.sample.min(self.sent - i64::from(age));
        let end = source
            .checked_add(lower)?
            .checked_add(200000)?
            .min(now.checked_add(200000)?);
        (end > now).then_some(end)
    }
}

// Shadow-only session. A stopped or expired epoch cannot be resurrected.
pub struct Shadow {
    pub session: u64,
    pub epoch: u32,
    pub version: u8,
    last: u64,
    deadline: Option<i64>,
    retired: bool,
}
#[derive(PartialEq, Debug)]
pub enum Action {
    Ignore,
    Neutral,
    Movement(Packet),
}
impl Shadow {
    pub fn new(session: u64, epoch: u32, version: u8) -> Self {
        Self {
            session,
            epoch,
            version,
            last: 0,
            deadline: None,
            retired: false,
        }
    }
    pub fn expire(&mut self, now: i64) -> bool {
        if self.deadline.is_some_and(|d| now >= d) {
            self.retired = true;
            self.deadline = None;
            true
        } else {
            false
        }
    }
    pub fn admit(&mut self, p: Packet, now: i64, lower: i64) -> Action {
        if self.expire(now) {
            return Action::Neutral;
        }
        if self.retired
            || p.session != self.session
            || p.seq <= self.last
            || p.version != self.version
        {
            return Action::Ignore;
        }
        if p.flags & 16 == 0 && p.epoch != self.epoch {
            return Action::Ignore;
        }
        if p.flags & 49 != 1 {
            self.retired = true;
            self.deadline = None;
            return Action::Neutral;
        }
        let Some(end) = p.deadline(now, lower) else {
            return Action::Ignore;
        };
        self.deadline = Some(end);
        self.last = p.seq;
        Action::Movement(p)
    }
}

pub mod bridge;
pub mod capture;
pub mod control;
pub mod controller;
pub mod holds;
pub mod host;
pub mod ingress;
pub mod ipc;
pub mod pipeline;
pub mod receiver;
pub mod status;
pub mod transport;
#[cfg(windows)]
#[allow(unsafe_code)]
pub mod windows;
