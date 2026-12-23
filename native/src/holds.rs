// V5 momentary holds only. Never convert a brief Racing hold into a tap.
use crate::Packet;
#[derive(Default)]
pub struct Holds {
    contacts: [u32; 14],
    generation: Option<u32>,
    epoch: Option<u32>,
    sequence: u64,
    publication: i64,
    expiry: i64,
    held: u16,
}
#[derive(Debug, Clone, Default, PartialEq)]
pub struct Transition {
    pub pulses: u16,
    pub ends: [i64; 14],
    pub cancel: u16,
    pub begins: u16,
    pub held: u16,
    pub until: i64,
}
fn older(a: u32, b: u32) -> bool {
    a.wrapping_sub(b) >= 0x80000000
}
impl Holds {
    pub fn expire(&mut self, now: i64) -> u16 {
        if now >= self.expiry {
            std::mem::take(&mut self.held)
        } else {
            0
        }
    }
    pub(crate) fn eligible(&self, now: i64) -> bool {
        self.expiry > now
    }
    pub fn leave_extended(&mut self) {
        self.held = 0;
        self.epoch = None;
    }
    // One authenticated session per instance. Apply cancel before begins.
    pub fn observe(
        &mut self,
        p: &Packet,
        now: i64,
        lower: i64,
        driving: bool,
    ) -> Option<Transition> {
        let d = p.digital?;
        if p.seq <= self.sequence
            || !(0..40000).contains(&now.checked_sub(p.sent.checked_add(lower)?)?)
        {
            return None;
        }
        self.sequence = p.seq;
        if self.generation.is_some()
            && ((self.epoch != Some(p.epoch) && self.generation == Some(d.generation))
                || older(d.generation, self.generation?)
                || d.contacts
                    .iter()
                    .zip(self.contacts)
                    .any(|(&a, b)| older(a, b)))
        {
            return None;
        }
        let mut change = Transition::default();
        let first = self.generation.is_none();
        if self.generation != Some(d.generation) {
            change.cancel = 0xf3ff;
            self.held = 0
        }
        self.epoch = Some(p.epoch);
        self.generation = Some(d.generation);
        let stamp = if d.age == 65535 {
            0
        } else {
            p.sent - i64::from(d.age)
        };
        let bound = stamp.checked_add(lower)?;
        let mut end = if stamp > 0 && stamp >= self.publication && bound <= now {
            bound.checked_add(50000)?
        } else {
            0
        };
        if stamp == self.publication {
            end = end.min(self.expiry)
        }
        let continuous = now < self.expiry;
        self.publication = self.publication.max(stamp);
        self.expiry = end;
        for i in 0..14 {
            let bit = 1u16 << if i < 10 { i } else { i + 2 };
            let changed = d.contacts[i] != self.contacts[i];
            if changed {
                change.cancel |= bit
            }
            let edge = d.contacts[i] & 1 != 0 && (first || changed);
            if driving
                && p.flags & 241 == 65
                && end > now
                && d.held & bit != 0
                && (edge || continuous && self.held & bit != 0)
            {
                change.held |= bit;
                if edge {
                    change.begins |= bit
                }
            }
        }
        self.contacts = d.contacts;
        change.cancel |= self.held & !change.held;
        self.held = change.held;
        if self.held != 0 {
            change.until = end
        }
        Some(change)
    }
}
