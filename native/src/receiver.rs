use crate::{
    holds::{Holds, Transition},
    Decoder, Packet,
};
#[derive(Default)]
pub struct Clock {
    at: i64,
    offset: f64,
    error: f64,
    count: u8,
}
impl Clock {
    fn error(&self, t: i64) -> f64 {
        self.error + (t - self.at) as f64 * 0.0005
    }
    pub fn bound(&self, t: i64) -> Option<f64> {
        (self.at > 0 && t >= self.at && t - self.at <= 10_000_000 && self.error(t) <= 10_000.)
            .then(|| self.offset - self.error(t))
    }
    pub fn sync(&mut self, a: i64, b: i64, c: i64, d: i64) -> bool {
        if a <= 0 || b <= 0 || d < a || c < b || d < self.at {
            return false;
        }
        let rtt = d - a - (c - b);
        if !(0..=18000).contains(&rtt) {
            return false;
        }
        let mut offset = ((a as f64 - b as f64) + (d as f64 - c as f64)) / 2.;
        let mut error = rtt as f64 / 2. + 1000.;
        if let Some(old) = self.bound(d) {
            let lo = old.max(offset - error);
            let hi = (self.offset + self.error(d)).min(offset + error);
            if lo > hi {
                *self = Self::default();
                return false;
            }
            error = (hi - lo) / 2.;
            offset = lo + error
        } else {
            self.count = 0
        }
        self.at = d;
        self.offset = offset;
        self.error = error;
        self.count = self.count.saturating_add(1);
        true
    }
}
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Mode {
    Waiting,
    Driving,
    Recovering,
    Closed,
}
#[derive(Debug, Default, PartialEq)]
pub enum Event {
    #[default]
    Ignore,
    Neutral,
    Proof,
    IdleMenu {
        until: i64,
        proof: bool,
    },
    Move {
        packet: Packet,
        deadline: i64,
        buttons: Transition,
    },
}
pub struct Receiver {
    decoder: Decoder,
    id: u64,
    version: u8,
    extended: bool,
    clock: Clock,
    seq: u64,
    epoch: u32,
    mode: Mode,
    gyro: bool,
    neutral: Option<i64>,
    until: i64,
    challenge: i64,
    host: i64,
    holds: Holds,
    taps: [i64; 14],
    next: [i64; 14],
    was_extended: bool,
    idle_menu: bool,
    pub(crate) recoveries: u32,
    pub(crate) posture: bool,
    proof: Option<Packet>,
}
impl Receiver {
    pub fn new(id: u64, key: &[u8; 32], version: u8, extended: bool) -> Self {
        Self {
            decoder: Decoder::new(key),
            id,
            version,
            extended,
            clock: Clock::default(),
            seq: 0,
            epoch: 1,
            mode: Mode::Waiting,
            gyro: false,
            neutral: None,
            until: 0,
            challenge: 0,
            host: 0,
            holds: Holds::default(),
            taps: [0; 14],
            next: [0; 14],
            was_extended: false,
            idle_menu: false,
            recoveries: 0,
            posture: false,
            proof: None,
        }
    }
    pub(crate) fn synced(&self, now: i64) -> bool {
        self.clock.count >= 8 && self.clock.bound(now).is_some()
    }
    pub(crate) fn retire_output(&mut self, now: i64) -> Event {
        self.host = 0;
        // Android accepts an unsolicited withdrawal only with active authority.
        // In idle, reset proof and the controller barrier without changing the
        // phone epoch. Keep the authenticated sequence high-water mark.
        if self.mode == Mode::Waiting {
            self.clear_authority(now, Mode::Waiting)
        } else if self.mode == Mode::Closed {
            Event::Neutral
        } else {
            self.stop(now)
        }
    }
    pub(crate) fn stop(&mut self, now: i64) -> Event {
        self.withdraw(now, Mode::Waiting)
    }
    pub(crate) fn pause_pose(&mut self, now: i64, ready: bool) -> Event {
        let allowed = ready && self.mode == Mode::Driving && self.gyro && self.synced(now);
        let event = self.stop(now);
        self.posture = allowed && self.mode != Mode::Closed;
        event
    }
    pub(crate) fn resume_pose(&mut self, now: i64, ready: bool) {
        if !self.posture || !ready || !self.synced(now) || self.epoch == u32::MAX {
            return;
        }
        let Some(p) = self.proof else { return };
        let Some(lower) = self.clock.bound(now) else {
            return;
        };
        let source = p.sample.min(p.sent - i64::from(p.sensor_age.max(p.ui_age)));
        if source as f64 + lower <= (now - 50000) as f64
            || p.deadline(now, lower.floor() as i64).is_none()
        {
            return;
        }
        self.epoch += 1;
        self.posture = false;
        self.proof = None;
        self.mode = Mode::Driving;
        self.until = now.saturating_add(200000)
    }
    pub(crate) fn telemetry(&self, now: i64) -> (u64, f64) {
        (
            self.seq,
            if self.synced(now) {
                self.clock.error(now)
            } else {
                0.
            },
        )
    }
    pub fn epoch(&self) -> u32 {
        self.epoch
    }
    pub fn mode(&self) -> Mode {
        self.mode
    }
    pub fn sync(&mut self, a: i64, b: i64, c: i64, d: i64) -> bool {
        if self.clock.at > 0 && d >= self.clock.at && self.clock.bound(d).is_none() {
            self.close();
            return false;
        }
        let ok = self.clock.sync(a, b, c, d);
        if !ok
            && self.clock.at == 0
            && (self.mode != Mode::Waiting || self.neutral.is_some() || self.posture)
        {
            self.close();
        }
        ok
    }
    // Only a completed, verified output advances this watchdog.
    pub fn completed(&mut self, stamp: i64, now: i64) -> Event {
        if stamp > now
            || stamp <= 0
            || now - stamp >= 150000
            || self.host != 0 && now - self.host >= 150000
        {
            return self.close();
        }
        self.host = self.host.max(stamp);
        Event::Ignore
    }
    pub fn close(&mut self) -> Event {
        self.mode = Mode::Closed;
        self.neutral = None;
        Event::Neutral
    }
    fn withdraw(&mut self, now: i64, mode: Mode) -> Event {
        if self.epoch == u32::MAX {
            return self.close();
        }
        self.epoch += 1;
        self.clear_authority(now, mode)
    }
    fn clear_authority(&mut self, now: i64, mode: Mode) -> Event {
        self.mode = mode;
        self.posture = false;
        self.proof = None;
        self.neutral = None;
        self.challenge = now;
        self.until = now.saturating_add(1_000_000);
        self.holds.leave_extended();
        self.idle_menu = false;
        Event::Neutral
    }
    pub fn poll(&mut self, now: i64) -> Event {
        if self.mode == Mode::Closed {
            return Event::Ignore;
        }
        if self.host != 0 && (now < self.host || now - self.host >= 150000)
            || self.clock.at > 0 && self.clock.bound(now).is_none()
        {
            return self.close();
        }
        match self.mode {
            Mode::Driving if now >= self.until => self.withdraw(now, Mode::Recovering),
            Mode::Recovering if now >= self.until => self.close(),
            _ => Event::Ignore,
        }
    }
    pub fn arm(&mut self, now: i64, gyro: bool, verified_neutral: bool) -> bool {
        if self.poll(now) != Event::Ignore
            || self.posture
            || self.mode != Mode::Waiting
            || self.host == 0
            || !verified_neutral
            || self.clock.count < 8
            || self.gyro != gyro
            || self.epoch == u32::MAX
            || !self
                .neutral
                .is_some_and(|n| (0..=100000).contains(&(now - n)))
        {
            return false;
        }
        self.epoch += 1;
        self.mode = Mode::Driving;
        self.until = now.saturating_add(200000);
        true
    }
    pub fn ingest(&mut self, b: &[u8], now: i64, verified_neutral: bool) -> Event {
        self.ingest_timed(b, now, verified_neutral, None)
    }
    pub(crate) fn ingest_timed(
        &mut self,
        b: &[u8],
        now: i64,
        verified_neutral: bool,
        stamp: Option<&mut i64>,
    ) -> Event {
        let barrier = self.poll(now);
        if self.mode == Mode::Closed {
            return barrier;
        }
        let decoded = self.decoder.decode(b);
        if let Some(t) = stamp {
            *t = crate::host::clock().0;
        }
        let Some(p) = decoded else {
            return barrier;
        };
        if p.session != self.id
            || p.seq <= self.seq
            || !(p.version == self.version || self.extended && p.version == 5)
        {
            return barrier;
        }
        if p.flags & 16 != 0 {
            self.seq = p.seq;
            return self.withdraw(now, Mode::Waiting);
        }
        if barrier != Event::Ignore || p.epoch != self.epoch {
            return barrier;
        }
        if self.posture != (p.flags & 128 != 0) {
            if self.posture {
                self.proof = None;
                self.seq = p.seq
            }
            return Event::Ignore;
        }
        if p.flags & 32 != 0 {
            self.seq = p.seq;
            return self.suspend(now);
        }
        let Some(lo) = self.clock.bound(now) else {
            return Event::Ignore;
        };
        let sent = p.sent as f64 + lo;
        if !(0.0..=40000.).contains(&(now as f64 - sent)) {
            return Event::Ignore;
        }
        let gyro = p.flags & 8 != 0;
        // Idle Start/Menu is a digital-only command. It cannot create an
        // armed lease or stand in for a fresh gyro sample.
        let idle = self.mode == Mode::Waiting
            && !self.posture
            && p.flags & 1 == 0
            && p.steer == 0
            && p.brake == 0
            && p.throttle == 0;
        let mut menu = None;
        if idle && p.flags & 64 == 0 && self.idle_menu {
            self.seq = p.seq;
            self.idle_menu = false;
            return Event::IdleMenu {
                until: 0,
                proof: false,
            };
        }
        if idle
            && p.flags & 66 == 66
            && p.ui_age <= 50000
            && self.synced(now)
            && (p.menu > 0 || p.digital.is_some_and(|d| d.taps[4] != 65535))
        {
            let update = self.buttons(&p, now, lo.floor() as i64);
            if verified_neutral && update.pulses & 16 != 0 {
                self.idle_menu = true;
                menu = Some(update.ends[4]);
            }
        }
        if let Some(until) = menu {
            self.seq = p.seq;
            let fresh = p
                .sample
                .min(p.sent - i64::from(p.ui_age.max(if gyro { p.sensor_age } else { 0 })))
                as f64
                + lo;
            let proof = (!gyro || p.flags & 4 != 0 && p.sensor_age <= 50000)
                && p.sent - p.sample <= 50000
                && fresh > self.challenge as f64;
            if proof {
                self.neutral = Some(now);
                self.gyro = gyro
            }
            return Event::IdleMenu { until, proof };
        }
        let age = p.ui_age.max(if gyro { p.sensor_age } else { 0 });
        let source = p.sample.min(p.sent - i64::from(age)) as f64 + lo;
        let end = (source + 200000.) as i64;
        if end <= now {
            return Event::Ignore;
        }
        if p.flags & 2 == 0 || age > 50000 || p.sent - p.sample > 50000 || gyro && p.flags & 4 == 0
        {
            return self.suspend(now);
        }
        self.seq = p.seq;
        if self.posture {
            if source > self.challenge as f64 {
                self.proof = Some(p);
                return Event::Proof;
            }
            return Event::Ignore;
        }
        if p.flags & 1 == 0 {
            if self.mode == Mode::Driving {
                return self.withdraw(now, Mode::Waiting);
            }
            if self.mode == Mode::Waiting
                && p.steer == 0
                && p.brake == 0
                && p.throttle == 0
                && source > self.challenge as f64
            {
                self.neutral = Some(now);
                self.gyro = gyro;
                return Event::Proof;
            }
            return Event::Ignore;
        }
        if self.gyro != gyro {
            return Event::Ignore;
        }
        if self.mode == Mode::Recovering && verified_neutral && source > self.challenge as f64 {
            self.recoveries += 1;
            self.mode = Mode::Driving
        }
        if self.mode != Mode::Driving {
            return Event::Ignore;
        }
        self.until = end.min(now.saturating_add(200000));
        let buttons = self.buttons(&p, now, lo.floor() as i64);
        Event::Move {
            packet: p,
            deadline: self.until,
            buttons,
        }
    }
    pub(crate) fn suspend(&mut self, now: i64) -> Event {
        if self.mode == Mode::Driving {
            self.withdraw(now, Mode::Recovering)
        } else {
            Event::Ignore
        }
    }
    fn buttons(&mut self, p: &Packet, now: i64, lower: i64) -> Transition {
        let mut out = Transition::default();
        let mut taps = [65535u16; 14];
        if let Some(d) = p.digital {
            let Some(change) = self.holds.observe(p, now, lower, true) else {
                return out;
            };
            out = change;
            self.was_extended = true;
            taps = d.taps;
            if d.age == 65535
                || p.sent
                    .saturating_add(lower)
                    .saturating_sub(i64::from(d.age))
                    <= now - 50000
            {
                for (i, &age) in taps.iter().enumerate() {
                    if age != 65535 {
                        self.taps[i] = self.taps[i].max(p.sent - i64::from(age))
                    }
                }
                out.cancel = 0xf3ff;
                return out;
            }
        } else if self.was_extended {
            self.holds.leave_extended();
            out.cancel = 0xf3ff;
            self.was_extended = false
        }
        if p.flags & 64 == 0 {
            out.cancel = 0xf3ff;
            return out;
        }
        for (i, age) in taps.iter().enumerate() {
            let stamp = if i == 4 && p.version == 4 {
                p.menu
            } else if *age != 65535 {
                p.sent - i64::from(*age)
            } else {
                0
            };
            if stamp <= self.taps[i] {
                continue;
            }
            self.taps[i] = stamp;
            let start = stamp.saturating_add(lower);
            if now >= self.next[i] && start <= now && start > now - 40000 && start > self.challenge
            {
                out.pulses |= 1 << if i < 10 { i } else { i + 2 };
                out.ends[i] = start.saturating_add(40000);
                self.next[i] = now.saturating_add(120000);
            }
        }
        out
    }
}

#[test]
fn idle_host_loss_preserves_android_epoch_and_invalidates_proof() {
    let mut r = Receiver::new(1, &[0; 32], 4, false);
    r.seq = 17;
    r.neutral = Some(100);
    r.host = 100;
    assert_eq!(r.retire_output(101), Event::Neutral);
    assert_eq!(
        (r.epoch(), r.seq, r.host, r.neutral, r.challenge),
        (1, 17, 0, None, 101)
    );
    assert_eq!(r.mode(), Mode::Waiting);
    r.stop(102);
    assert_eq!(r.epoch(), 2);
}
