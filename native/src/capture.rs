// Session-local DB-11 prefix. No packet bodies, credentials or ETW.
// Each lane has one producer. The consumer runs only after worker retirement.
use crate::host::clock;
use crate::{host::Completed, receiver::Event};
use crossbeam_queue::ArrayQueue;
use std::sync::atomic::{AtomicI64, AtomicU64, Ordering::Relaxed};
use std::{
    io::{self, Write},
    path::Path,
};
struct Lane<T> {
    q: ArrayQueue<T>,
    miss: AtomicU64,
    missed_rows: AtomicU64,
    tail: ArrayQueue<(T, i64)>,
    lost_tail_rows: AtomicU64,
    previous: AtomicI64,
}
impl<T> Lane<T> {
    fn new(n: usize) -> Self {
        Self {
            q: ArrayQueue::new(n),
            miss: AtomicU64::new(0),
            missed_rows: Default::default(),
            tail: ArrayQueue::new(512),
            lost_tail_rows: Default::default(),
            previous: Default::default(),
        }
    }
    fn pop(&self, tail: bool) -> Option<(T, i64)> {
        if tail {
            self.tail.pop()
        } else {
            self.q.pop().map(|v| (v, 0))
        }
    }
    fn lost(&self, tail: bool) -> u64 {
        if tail {
            self.lost_tail_rows.load(Relaxed)
        } else {
            self.missed_rows.load(Relaxed)
        }
    }
    fn add(&self, t: T, rows: u64, at: i64, slow: bool) {
        let before = self.previous.load(Relaxed);
        self.previous.store(at, Relaxed);
        if let Err(value) = self.q.push(t) {
            self.miss.fetch_add(1, Relaxed);
            self.missed_rows.fetch_add(rows, Relaxed);
            if (slow || before > 0 && at - before >= 5000)
                && self.tail.push((value, before)).is_err()
            {
                self.lost_tail_rows.fetch_add(rows, Relaxed);
            }
        }
    }
}
fn process_cpu() -> Option<u64> {
    #[cfg(windows)]
    {
        crate::windows::current_cpu_us()
    }
    #[cfg(not(windows))]
    {
        None
    }
}
pub(crate) type Stamps = [i64; 9];
type Row = [i64; 8];
struct Input {
    seq: u64,
    phone: Row,
    rx: Row,
    digital: Option<Row>,
}
struct Output {
    pipe: u32,
    seq: u64,
    read: Row,
    submit: Row,
    completed: Row,
}
pub struct Capture {
    id: u64,
    accepted: i64,
    authenticated: i64,
    cpu_start: Option<u64>,
    cpu_at: i64,
    host_cpu: AtomicU64,
    host_wall: AtomicU64,
    ordinal: AtomicI64,
    last_seq: AtomicU64,
    pipe: AtomicU64,
    coalesced: AtomicU64,
    first_packet: AtomicI64,
    first_sync: AtomicI64,
    last_buttons: AtomicU64,
    first_armed: AtomicI64,
    first_output: AtomicI64,
    first_fresh: AtomicI64,
    packets: Lane<Input>,
    clocks: Lane<[i64; 4]>,
    writes: Lane<(u32, u64, Row)>,
    outputs: Lane<Output>,
}
impl Capture {
    pub fn new(id: u64) -> Self {
        Self::bounded(id, 49152)
    }
    pub fn connection(&mut self, accepted: i64, authenticated: i64) {
        self.accepted = accepted;
        self.authenticated = authenticated;
    }
    #[cfg(windows)]
    pub fn retired(&self, child: &std::process::Child, spawn: i64) {
        if let Some(cpu) = crate::windows::child_cpu_us(child) {
            self.host_cpu.fetch_add(cpu, Relaxed);
            self.host_wall
                .fetch_add((clock().0 - spawn).max(0) as u64, Relaxed);
        }
    }
    fn bounded(id: u64, n: usize) -> Self {
        Self {
            id,
            accepted: 0,
            authenticated: 0,
            host_cpu: Default::default(),
            host_wall: Default::default(),
            ordinal: Default::default(),
            last_seq: Default::default(),
            pipe: Default::default(),
            coalesced: Default::default(),
            first_packet: Default::default(),
            first_sync: Default::default(),
            last_buttons: Default::default(),
            first_armed: Default::default(),
            first_output: Default::default(),
            first_fresh: Default::default(),
            packets: Lane::new(n),
            clocks: Lane::new(4096),
            writes: Lane::new(n),
            outputs: Lane::new(n),
            cpu_at: clock().0,
            cpu_start: process_cpu(),
        }
    }
    pub fn exchange(&self, t: [i64; 4]) {
        if self.first_sync.load(Relaxed) == 0 {
            self.first_sync.store(t[3], Relaxed);
        }
        self.clocks.add(t, 1, 0, false)
    }
    pub fn packet(&self, event: &Event, accepted: bool, bytes: &[u8], t: [i64; 5]) {
        let [received, dequeued, gate, decoded, end] = t;
        let (seq, phone, digital, flags) = if let Event::Move {
            packet: p,
            buttons: b,
            ..
        } = event
        {
            let (x, l, r) = p.report();
            let digital = (b.pulses | b.cancel | b.begins | b.held != 0).then_some([
                end,
                b.held.into(),
                b.pulses.into(),
                b.cancel.into(),
                b.begins.into(),
                0,
                0,
                0,
            ]);
            (
                p.seq,
                [
                    p.sent,
                    p.sent.saturating_sub(i64::from(p.ui_age)),
                    p.sample,
                    (p.flags & 8 != 0) as i64,
                    x.into(),
                    l.into(),
                    r.into(),
                    p.epoch.into(),
                ],
                digital,
                5,
            )
        } else if accepted {
            // Only parse fixed fields after successful authentication and admission.
            let read = |i| i64::from_le_bytes(bytes[i..i + 8].try_into().unwrap());
            (
                read(16) as u64,
                [
                    read(24),
                    read(24).saturating_sub(
                        u32::from_le_bytes(bytes[64..68].try_into().unwrap()) as i64
                    ),
                    read(32),
                    0,
                    0,
                    0,
                    0,
                    0,
                ],
                None,
                1,
            )
        } else {
            (0, [0; 8], None, 0)
        };
        if self.first_packet.load(Relaxed) == 0 {
            self.first_packet.store(received, Relaxed);
        }
        if flags == 5 && self.first_armed.load(Relaxed) == 0 {
            self.first_armed.store(end, Relaxed);
        }
        let edge = digital.is_some_and(|v| v[2] | v[3] | v[4] != 0);
        self.packets.add(
            Input {
                seq,
                phone,
                digital,
                rx: [
                    received,
                    dequeued,
                    gate,
                    decoded,
                    end,
                    bytes.len() as i64,
                    0,
                    flags,
                ],
            },
            2 + u64::from(digital.is_some()),
            if flags == 5 { received } else { 0 },
            edge || end - received >= 2000,
        )
    }
    pub fn bridge(&self, pipe: u32, seq: u64, event: &Event, start: i64, end: i64) {
        if let Event::Move { packet, .. } = event {
            self.writes.add(
                (pipe, packet.seq, [seq as i64, start, end, 0, 0, 0, 0, 0]),
                1,
                start,
                end - start >= 2000,
            )
        }
    }
    pub fn output(&self, pipe: u32, c: &Completed, t: Stamps) {
        let [read, accepted, selected, start, returned, verify, ordinal, enter, action] = t;
        let [lo, hi, b, a] = c.axes;
        let flags = i64::from(c.state) + if c.real && c.matched { 1280 } else { 0 };
        if self.first_output.load(Relaxed) == 0 {
            self.first_output.store(c.time, Relaxed);
        }
        if c.state == 1 && self.first_fresh.load(Relaxed) == 0 {
            self.first_fresh.store(c.time, Relaxed);
        }
        // Status is latest-only. Count ordinal holes even after prefix exhaustion.
        if self.pipe.load(Relaxed) != u64::from(pipe) {
            self.pipe.store(pipe.into(), Relaxed);
            self.ordinal.store(0, Relaxed);
            self.last_seq.store(0, Relaxed);
            self.last_buttons.store(0, Relaxed);
            self.outputs.previous.store(0, Relaxed);
        }
        let skipped = ordinal
            .saturating_sub(self.ordinal.load(Relaxed))
            .saturating_sub(1);
        self.ordinal.store(ordinal, Relaxed);
        if skipped > 0 {
            self.coalesced.fetch_add(skipped as u64, Relaxed);
        }
        let transition = self.last_buttons.load(Relaxed) != u64::from(c.buttons);
        if transition {
            self.last_buttons.store(c.buttons.into(), Relaxed);
        }
        let include_read = read > 0 && c.seq != self.last_seq.load(Relaxed);
        if include_read {
            self.last_seq.store(c.seq, Relaxed);
        }
        self.outputs.add(
            Output {
                pipe,
                seq: c.seq,
                read: [read, 0, accepted, 0, 0, 0, 0, include_read as i64],
                submit: [
                    start,
                    verify,
                    i16::from_le_bytes([lo, hi]).into(),
                    b.into(),
                    a.into(),
                    c.buttons.into(),
                    enter,
                    action,
                ],
                completed: [
                    start, returned, c.time, selected, ordinal, 0, returned, flags,
                ],
            },
            2 + u64::from(include_read),
            if c.state == 1 { c.time } else { 0 },
            skipped > 0
                || transition
                || action == 2
                || c.time - selected >= 2000
                || include_read && selected - read >= 2000,
        )
    }
    pub fn save(self, dir: &Path) -> io::Result<()> {
        let cpu = self
            .cpu_start
            .zip(process_cpu())
            .map(|(a, b)| (b.saturating_sub(a), clock().0 - self.cpu_at));
        std::fs::create_dir(dir)?;
        for role in ["receiver", "host"] {
            let mut f = io::BufWriter::new(std::fs::File::create_new(
                dir.join(format!("drivebench-latency-{role}-minimal.csv")),
            )?);
            writeln!(
                f,
                "drivebench-latency-minimal-v1,{role}\ndb11-policy,B,immediate"
            )?;
            if role == "receiver" {
                if let Some((used, wall)) = cpu {
                    writeln!(f, "db11-cpu,{used},{wall}")?;
                }
                for (stage, time) in [
                    ("accepted", self.accepted),
                    ("authenticated", self.authenticated),
                    ("capture-ready", self.cpu_at),
                    ("first-clock-reply", self.first_sync.load(Relaxed)),
                    ("first-udp", self.first_packet.load(Relaxed)),
                    ("first-output", self.first_output.load(Relaxed)),
                    ("first-armed", self.first_armed.load(Relaxed)),
                    ("first-fresh", self.first_fresh.load(Relaxed)),
                ] {
                    if time > 0 {
                        writeln!(f, "db11-connection,{stage},{time}")?;
                    }
                }
            } else {
                let wall = self.host_wall.load(Relaxed);
                if wall > 0 {
                    writeln!(f, "db11-cpu,{},{wall}", self.host_cpu.load(Relaxed))?;
                }
                writeln!(f, "db11-native-coalesced,{}", self.coalesced.load(Relaxed))?;
            }
            for tail in [false, true] {
                let tag = if tail { "db11-tail" } else { "db11" };
                let mut saved = 0u64;
                let mut row =
                    |name: &str, seq: u64, pipe: u32, v: Row, before: i64| -> io::Result<()> {
                        saved += 1;
                        write!(f, "{tag},{name},{},{seq},{pipe}", self.id)?;
                        for x in v {
                            write!(f, ",{x}")?;
                        }
                        if tail {
                            write!(f, ",{before}")?;
                        }
                        writeln!(f)
                    };
                let missed = if role == "receiver" {
                    while let Some((p, before)) = self.packets.pop(tail) {
                        row("Phone", p.seq, 0, p.phone, before)?;
                        row("Receiver", p.seq, 0, p.rx, before)?;
                        if let Some(d) = p.digital {
                            row("DigitalUpdate", p.seq, 0, d, before)?;
                        }
                    }
                    while let Some(([a, b, c, d], before)) = self.clocks.pop(tail) {
                        row("ClockExchange", 0, 0, [a, b, c, d, 0, 0, 0, 0], before)?;
                    }
                    while let Some(((pipe, seq, v), before)) = self.writes.pop(tail) {
                        row("Bridge", seq, pipe, v, before)?;
                    }
                    self.packets.lost(tail) + self.clocks.lost(tail) + self.writes.lost(tail)
                } else {
                    while let Some((o, before)) = self.outputs.pop(tail) {
                        if o.read[7] != 0 {
                            row("HostRead", o.seq, o.pipe, o.read, before)?;
                        }
                        row("HostSubmit", o.seq, o.pipe, o.submit, before)?;
                        row("HostCompleted", o.seq, o.pipe, o.completed, before)?;
                    }
                    self.outputs.lost(tail)
                };
                writeln!(f, "{tag}-coverage,{},{}", saved + missed, saved)?;
            }
            writeln!(
                f,
                "db11-native-omitted,packets,{},writes,{},outputs,{},clock,{}",
                self.packets.miss.load(Relaxed),
                self.writes.miss.load(Relaxed),
                self.outputs.miss.load(Relaxed),
                self.clocks.miss.load(Relaxed)
            )?;
            f.flush()?;
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn prefix_is_bounded_and_simulation_never_claims_xinput() {
        let trace = Capture::bounded(123, 1);
        for t in [10, 20] {
            trace.packet(&Event::Ignore, false, &[], [t; 5]);
        }
        assert_eq!(trace.packets.miss.load(Relaxed), 1);
        assert_eq!(trace.packets.q.pop().unwrap().rx[0], 10);
        let mut c = Completed {
            time: 25,
            seq: 7,
            epoch: 1,
            state: 1,
            real: false,
            matched: true,
            buttons: 0,
            axes: [0; 4],
        };
        for (real, matched, flags) in [(false, true, 1), (true, false, 1), (true, true, 1281)] {
            c.real = real;
            c.matched = matched;
            trace.output(1, &c, [1, 2, 3, 4, 5, 6, 7, 4, 4]);
            assert_eq!(trace.outputs.q.pop().unwrap().completed[7], flags);
        }
    }

    #[test]
    fn tail_pairs_and_overwrites_are_independent_of_prefix_capacity() {
        let trace = Capture::bounded(1, 1);
        let mut c = Completed {
            time: 100,
            seq: 1,
            epoch: 1,
            state: 1,
            real: true,
            matched: true,
            buttons: 0,
            axes: [0; 4],
        };
        trace.output(20, &c, [1, 2, 3, 4, 6, 7, 1, 5, 4]);
        c.time = 2100;
        c.seq = 2;
        trace.output(20, &c, [2001, 2002, 2003, 2004, 2006, 2007, 2, 2005, 4]);
        c.time = 8100;
        c.seq = 4;
        trace.output(20, &c, [8001, 8002, 8003, 8004, 8006, 8007, 4, 8005, 4]);
        assert_eq!(trace.outputs.lost(false), 6);
        assert_eq!(trace.coalesced.load(Relaxed), 1);
        let (o, before) = trace.outputs.pop(true).unwrap();
        assert_eq!(before, 2100);
        assert_eq!(o.submit, [8004, 8007, 0, 0, 0, 0, 8005, 4]);
        assert_eq!(o.completed, [8004, 8006, 8100, 8003, 4, 0, 8006, 1281]);
        trace.output(21, &c, [8001, 8002, 8003, 8004, 8006, 8007, 1, 8005, 4]);
        assert_eq!(trace.coalesced.load(Relaxed), 1);
        assert!(trace.outputs.pop(true).is_none());
    }
    #[test]
    fn reserve_is_bounded_and_accounts_for_whole_dropped_pairs() {
        let lane = Lane::new(1);
        for n in 0..515 {
            lane.add(n, 2, n, true);
        }
        assert_eq!(lane.tail.len(), 512);
        assert_eq!(lane.lost(true), 4);
        assert_eq!(lane.lost(false), 1028);
    }
}
