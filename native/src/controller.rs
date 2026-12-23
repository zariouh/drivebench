// Independent Host state. Times are monotonic microseconds, converted down at
// the IPC boundary. No driver operation occurs while the input gate is held.
use crate::{host::clock, ipc::Signal};
use std::{
    io::{self, Read, Write},
    sync::Mutex,
};

const ALL: u16 = 0xf3ff;
const MENU: u16 = 16;
fn bit(i: usize) -> u16 {
    1 << if i < 10 { i } else { i + 2 }
}
fn valid(mask: u16) -> bool {
    mask & !ALL == 0 && mask & 3 != 3 && mask & 12 != 12
}
fn bad() -> io::Error {
    io::ErrorKind::InvalidData.into()
}
fn stamp(ticks: u64, freq: i64) -> io::Result<i64> {
    if ticks > i64::MAX as u64 || freq <= 0 {
        return Err(bad());
    }
    (ticks as i128 * 1_000_000 / freq as i128)
        .try_into()
        .map_err(|_| bad())
}
#[derive(Default)]
struct Edges {
    held: u16,
    pulses: u16,
    first: u16,
    release: u16,
    hold_until: i64,
    until: [i64; 14],
    menu_end: i64,
    submitted: u16,
}
impl Edges {
    fn clear(&mut self, mask: u16) {
        self.release |= self.submitted & mask;
        self.held &= !mask;
        self.pulses &= !mask;
        self.first &= !mask;
    }
    fn expire(&mut self, now: i64) {
        if now >= self.hold_until {
            self.clear(self.held)
        }
        if self.pulses != 0 {
            for i in 0..14 {
                if self.pulses & bit(i) != 0 && now >= self.until[i] {
                    self.clear(bit(i))
                }
            }
        }
    }
    fn pulse(&mut self, i: usize, end: i64, now: i64) {
        let b = bit(i);
        let active = self.held | self.pulses;
        if now < end && active & b == 0 && valid(active | b) {
            self.first |= b;
            self.pulses |= b;
            self.until[i] = end;
            if b == MENU {
                self.menu_end = now + 72000
            }
        }
    }
    fn commit(&mut self, mask: u16, now: i64) {
        if self.first & mask != 0 {
            for i in 0..14 {
                if self.first & mask & bit(i) != 0 {
                    self.until[i] = if i == 4 { self.menu_end } else { now + 72000 };
                }
            }
        }
        self.first &= !mask;
        self.submitted = mask;
        self.release = 0;
    }
}
#[derive(Clone, Copy, Default, Debug, PartialEq)]
pub struct Report {
    pub axes: [u8; 4],
    pub buttons: u16,
    pub epoch: u32,
    pub state: u8,
    pub seq: u64,
}
impl Report {
    fn status(self, now: i64, freq: i64, real: bool) -> [u8; 40] {
        let mut b = [0; 40];
        b[..4].copy_from_slice(match self.buttons {
            0 => b"DBS1",
            MENU => b"DBS4",
            _ => b"DBS5",
        });
        b[4] = self.state;
        b[5] = real as u8;
        b[6] = 1; // dry success or verified real submission only
        b[8..16].copy_from_slice(&((now as i128 * freq as i128 / 1000000) as i64).to_le_bytes());
        b[16..24].copy_from_slice(&self.seq.to_le_bytes());
        b[24..28].copy_from_slice(&self.epoch.to_le_bytes());
        b[28..32].copy_from_slice(&self.axes);
        b[32..34].copy_from_slice(
            &if self.buttons == MENU {
                1u16
            } else {
                self.buttons
            }
            .to_le_bytes(),
        );
        b
    }
}
#[derive(Default)]
pub struct Controller {
    idle_receipt: u64,
    read_times: (u64, i64, i64),
    current: Report,
    barrier: Option<Report>,
    edges: Edges,
    last: u64,
    revision: u64,
    applied: u64,
    deadline: i64,
    probe: i64,
    nonneutral: bool,
}
impl Controller {
    fn neutral(&mut self, state: u8, epoch: u32) {
        self.current = Report {
            state,
            epoch,
            seq: self.applied,
            ..Default::default()
        };
        self.edges.clear(ALL);
        self.barrier = Some(self.current);
    }
    fn expire(&mut self, now: i64) {
        if self.current.state == 1 && now >= self.deadline {
            self.neutral(2, self.current.epoch)
        }
        self.edges.expire(now)
    }
    // Invalid local IPC terminates the session. Stale or replayed frames
    // cannot renew either lease. Process one digital revision per envelope.
    pub fn accept(&mut self, b: &[u8], now: i64, freq: i64) -> io::Result<bool> {
        self.expire(now);
        if b.len() < 40 || &b[..4] != b"DBI1" || b[5] > 1 {
            return Err(bad());
        }
        let armed = b[5] != 0;
        let extended = b[4] == 5;
        let u64at = |i: usize| u64::from_le_bytes(b[i..i + 8].try_into().unwrap());
        let u16at = |i: usize| u16::from_le_bytes(b[i..i + 2].try_into().unwrap());
        let seq = u64at(8);
        let sent = stamp(u64at(16), freq)?;
        let deadline = stamp(u64at(24), freq)?;
        let epoch = u32::from_le_bytes(b[36..40].try_into().unwrap());
        let axes: [u8; 4] = b[32..36].try_into().unwrap();
        if b.len() != if extended { 176 } else { 40 }
            || seq == 0
            || epoch == 0
            || !matches!(
                (b[4], armed, b[6]),
                (1, _, 0) | (4, false, 1 | 2) | (5, true, 3) | (5, false, 4)
            )
            || !(b[7] == 0 || armed && matches!(b[7], 165 | 200 | 240 | 255))
            || (!armed && axes != [0; 4])
            || u16at(32) == 32768
            || deadline <= sent
            || deadline - sent > if armed { 200000 } else { 100000 }
        {
            return Err(bad());
        }
        if seq <= self.last || sent > now || self.current.state == 3 {
            return Ok(false);
        }
        self.last = seq;
        if !armed && b[4] == 1 {
            if deadline <= now
                || epoch < self.current.epoch
                || epoch == self.current.epoch && self.current.state == 2
            {
                return Ok(false);
            }
            if epoch != self.current.epoch || self.current.state != 0 {
                self.neutral(0, epoch)
            }
            return Ok(true);
        }
        if epoch != self.current.epoch || self.current.state == 2 {
            return Ok(false);
        }
        if b[4] == 4 {
            if b[6] == 2 {
                self.edges.clear(MENU)
            } else if self.edges.submitted & MENU == 0 {
                self.edges.pulse(4, deadline, now)
            }
            return Ok(true);
        }
        if extended {
            let rev = u64at(40);
            let hold = stamp(u64at(48), freq)?;
            let (held, pulses, cancel, begins) = (u16at(56), u16at(58), u16at(60), u16at(62));
            if rev == 0
                || !valid(held | pulses)
                || held & (pulses | MENU) != 0
                || begins & !held != 0
                || cancel & !ALL != 0
                || (held == 0) != (hold == 0)
                || hold - sent > 50000
            {
                return Err(bad());
            }
            let mut ends = [0; 14];
            for (i, end) in ends.iter_mut().enumerate() {
                *end = stamp(u64at(64 + i * 8), freq)?;
                if (*end == 0) != (pulses & bit(i) == 0) || *end - sent > 40000 {
                    return Err(bad());
                }
            }
            if rev <= self.revision {
                return Ok(false);
            }
            self.revision = rev;
            let e = &mut self.edges;
            e.clear(cancel);
            let active = deadline > now && (armed || self.current.state == 1);
            let levels = if active && hold > now {
                held & (e.held | begins)
            } else {
                0
            };
            e.clear(e.held & !levels);
            if valid(levels | e.pulses) {
                e.held = levels;
                e.hold_until = hold
            }
            for (i, end) in ends.into_iter().enumerate() {
                if active || (!armed && deadline > now && i == 4 && self.current.state == 0) {
                    e.pulse(i, end, now)
                }
            }
        }
        if deadline <= now {
            return Ok(false);
        }
        if !armed && extended && self.current.state == 0 {
            self.idle_receipt = seq;
        }
        if armed {
            self.current = Report {
                axes,
                seq,
                state: 1,
                epoch,
                buttons: 0,
            };
            self.deadline = deadline;
            if axes == [0; 4] && self.nonneutral && self.barrier.is_none() {
                self.barrier = Some(self.current)
            }
        }
        Ok(true)
    }
    // Exactly one output worker takes decisions. Any selected barrier must
    // finish before the latest replacement may be selected.
    pub fn select(&mut self, now: i64) -> Result<Report, i64> {
        let out = self.candidate(now)?;
        self.barrier = None;
        self.edges.commit(out.buttons, now);
        self.nonneutral = out.axes != [0; 4];
        self.probe = now + 40000;
        self.applied = out.seq;
        Ok(out)
    }
    // No barrier consumption, pulse start or application until final commit.
    fn candidate(&mut self, now: i64) -> Result<Report, i64> {
        self.expire(now);
        let pending = self.barrier;
        let mut out = pending.unwrap_or(self.current);
        let e = &mut self.edges;
        out.buttons = if pending.is_some() && out.state != 1 {
            0
        } else {
            (e.held | e.pulses) & !e.release
        };
        if pending.is_none()
            && out.seq == self.applied
            && out.buttons == e.submitted
            && now < self.probe
        {
            let mut due = self.probe;
            if out.state == 1 {
                due = due.min(self.deadline)
            }
            if e.held != 0 {
                due = due.min(e.hold_until)
            }
            if e.pulses != 0 {
                for i in 0..14 {
                    if e.pulses & bit(i) != 0 {
                        due = due.min(e.until[i])
                    }
                }
            }
            return Err(due);
        }
        Ok(out)
    }
    fn commit_output(&mut self, now: i64) -> Result<Report, i64> {
        let mut report = self.select(now)?;
        // The native reverse pipe can acknowledge an idle command without
        // attributing movement to it. Keep the movement cursor independent.
        if report.state == 0 {
            report.seq = report.seq.max(self.idle_receipt);
        }
        Ok(report)
    }
}

// A driver adapter may return success only after continuous readback matches.
pub trait Backend {
    fn submit(&mut self, report: Report) -> io::Result<()>;
    fn real(&self) -> bool;
    fn detach(&mut self) -> io::Result<()> {
        Ok(())
    }
    fn submit_times(&self) -> (i64, i64, i64) {
        (0, 0, 0)
    }
    fn observation(&self) -> [u8; 16] {
        [0; 16]
    }
}
pub struct Dry;
impl Backend for Dry {
    fn submit(&mut self, _: Report) -> io::Result<()> {
        Ok(())
    }
    fn real(&self) -> bool {
        false
    }
}
struct Shared {
    input: Mutex<Controller>,
    changed: Signal,
    capture: bool,
    status: Mutex<Option<([u8; 40], [u8; 16], crate::capture::Stamps)>>,
    published: Signal,
}
impl Shared {
    fn read(&self, mut src: impl Read, freq: i64) -> io::Result<()> {
        let mut buf = [0; 176];
        loop {
            src.read_exact(&mut buf[..40])?;
            let len = if buf[4] == 5 {
                src.read_exact(&mut buf[40..])?;
                176
            } else {
                40
            };
            let read = if self.capture { clock().0 } else { 0 };
            let mut input = self.input.lock().unwrap();
            if input.accept(&buf[..len], clock().0, freq)? && self.capture {
                input.read_times = (input.last, read, clock().0);
            }
            drop(input);
            self.changed.notify()?;
        }
    }
    fn disconnect(&self) {
        let mut g = self.input.lock().unwrap();
        let epoch = g.current.epoch;
        g.neutral(3, epoch);
        drop(g);
        let _ = self.changed.notify();
    }
    fn feedback(&self, mut dst: impl Write) -> io::Result<()> {
        loop {
            let next = self.status.lock().unwrap().take();
            if let Some((bytes, observation, timing)) = next {
                dst.write_all(&bytes)?;
                if bytes[5] != 0 {
                    dst.write_all(&observation)?;
                }
                if self.capture {
                    let mut stamps = [0; std::mem::size_of::<crate::capture::Stamps>()];
                    for (chunk, value) in stamps.chunks_exact_mut(8).zip(timing) {
                        chunk.copy_from_slice(&value.to_le_bytes());
                    }
                    dst.write_all(&stamps)?;
                }
                dst.flush()?;
                if bytes[4] == 3 {
                    return Ok(());
                }
            } else {
                self.published.wait(40)?;
            }
        }
    }
}

// Publish only completed, verified reports. A failed submission or readback
// gets one best-effort neutral attempt and terminates this owner.
fn deliver(backend: &mut impl Backend, report: Report, freq: i64) -> io::Result<[u8; 40]> {
    if let Err(e) = backend.submit(report) {
        let _ = backend.submit(Report::default());
        return Err(e);
    }
    Ok(report.status(clock().0, freq, backend.real()))
}

// Called from the standalone process only. Blocking stdin, status writes and
// device submission have independent workers. The parent supervises completion.
pub fn serve(mut backend: impl Backend) -> io::Result<()> {
    use std::{sync::Arc, thread};
    let freq = clock().1;
    let capture = std::env::var_os("DRIVEBENCH_HOST_TIMING").is_some();
    let mut ordinal = 0;
    let shared = Arc::new(Shared {
        capture,
        input: Mutex::default(),
        changed: Signal::new()?,
        status: Mutex::default(),
        published: Signal::new()?,
    });
    #[cfg(windows)]
    let timer = crate::windows::DeadlineTimer::new();
    let feedback = shared.clone();
    thread::Builder::new()
        .name("completed".into())
        .spawn(move || {
            if feedback.feedback(io::stdout().lock()).is_err() {
                feedback.disconnect()
            }
        })?;
    let reader = shared.clone();
    thread::Builder::new()
        .name("host-input".into())
        .spawn(move || {
            let _ = reader.read(io::stdin().lock(), freq);
            reader.disconnect()
        })?;
    loop {
        let mut input = shared.input.lock().unwrap();
        let mut selected = clock().0;
        let mut prior = None;
        let next = match input.candidate(selected) {
            Ok(_) => {
                // Let concurrent withdrawal win. Recompose under the gate at
                // the last revocable instant, without starving fresh movement.
                drop(input);
                input = shared.input.lock().unwrap();
                selected = clock().0;
                prior = capture.then(|| {
                    (
                        input.barrier.is_some() || input.current.state == 1 && selected >= input.deadline,
                        input.edges.submitted,
                        input.applied,
                    )
                });
                input.commit_output(selected)
            }
            Err(due) => Err(due),
        };
        let (seq, read, accepted) = input.read_times;
        drop(input);
        match next {
            Ok(report) => {
                let start = if capture { clock().0 } else { 0 };
                let bytes = deliver(&mut backend, report, freq)?;
                let mut stamps = crate::capture::Stamps::default();
                if let Some((barrier, buttons, applied)) = prior {
                    // Same ActionKind ordering as the C# OutputLoop.
                    let action = if barrier {
                        2
                    } else if buttons != report.buttons {
                        3
                    } else if report.seq != applied {
                        4
                    } else {
                        5
                    };
                    ordinal += 1;
                    let (enter, returned, verify) = backend.submit_times();
                    stamps = [
                        if report.seq == seq { read } else { 0 },
                        accepted,
                        selected,
                        start,
                        returned,
                        verify,
                        ordinal,
                        enter,
                        action,
                    ];
                }
                *shared.status.lock().unwrap() = Some((bytes, backend.observation(), stamps));
                shared.published.notify()?;
                if report.state == 3 {
                    return backend.detach();
                }
            }
            Err(due) => {
                let remaining = due - clock().0;
                if remaining <= 0 {
                    continue;
                }
                #[cfg(windows)]
                if timer.wait(&shared.changed, remaining)? {
                    continue;
                }
                shared.changed.wait(((remaining + 999) / 1000) as u32)?;
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn failure_cannot_acknowledge_submission() {
        struct Failed(usize);
        impl Backend for Failed {
            fn real(&self) -> bool {
                true
            }
            fn submit(&mut self, r: Report) -> io::Result<()> {
                self.0 += 1;
                if self.0 == 1 {
                    assert_eq!(r.buttons, 4096);
                    return Err(io::ErrorKind::TimedOut.into());
                }
                assert_eq!(r, Report::default());
                Ok(())
            }
        }
        let mut backend = Failed(0);
        assert!(deliver(
            &mut backend,
            Report {
                buttons: 4096,
                ..Default::default()
            },
            clock().1
        )
        .is_err());
        assert_eq!(backend.0, 2);
    }

    #[test]
    fn final_commit_rechecks_expiry_and_withdrawal() {
        for withdraw in [false, true] {
            let mut c = Controller::default();
            c.current = Report { seq: 1, state: 1, epoch: 1, axes: [1; 4], buttons: 0 };
            c.deadline = 100;
            c.edges.pulse(10, 99, 90);
            assert_eq!(c.candidate(91).unwrap().buttons, 4096);
            assert_eq!(c.applied, 0);
            if withdraw {
                c.neutral(0, 2);
            }
            let out = c.commit_output(100).unwrap();
            assert_eq!(out.state, if withdraw { 0 } else { 2 });
            assert_eq!((out.buttons, out.axes), (0, [0; 4]));
        }
    }

    #[test]
    fn idle_receipt_survives_release_and_next_barrier() {
        use crate::{ipc, receiver::Event};
        let mut c = Controller::default();
        let mut buf = [0; 176];
        let menu = Event::IdleMenu { until: 40001, proof: true };
        for (seq, event) in [(1, Event::Neutral), (2, menu)] {
            let b = ipc::encode(&mut buf, &event, seq, 1, 1, 1000000).unwrap();
            assert!(c.accept(b, 1, 1000000).unwrap());
            let report = c.commit_output(1).unwrap();
            if seq == 2 {
                assert_eq!((report.seq, report.buttons), (2, MENU));
            }
        }
        let release = c.commit_output(72001).unwrap();
        assert_eq!((release.seq, release.buttons), (2, 0));
        c.neutral(0, 2);
        assert_eq!(c.commit_output(72002).unwrap().seq, 2);
    }
}
