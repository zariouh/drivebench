use crate::receiver::Event;
// Absolute monotonic timestamps use the Host Stopwatch frequency.
pub fn encode<'a>(
    buf: &'a mut [u8; 176],
    event: &Event,
    sequence: u64,
    epoch: u32,
    now: i64,
    frequency: i64,
) -> Option<&'a [u8]> {
    if sequence == 0 || epoch == 0 || now < 0 || frequency <= 0 {
        return None;
    }
    let ticks = |us: i64| -> Option<i64> {
        i64::try_from(i128::from(us) * i128::from(frequency) / 1000000).ok()
    };
    buf.fill(0);
    buf[..5].copy_from_slice(b"DBI1\x01");
    buf[8..16].copy_from_slice(&sequence.to_le_bytes());
    buf[16..24].copy_from_slice(&ticks(now)?.to_le_bytes());
    buf[36..40].copy_from_slice(&epoch.to_le_bytes());
    if let Event::IdleMenu { until, .. } = event {
        buf[4] = 5;
        buf[6] = 4;
        buf[24..32].copy_from_slice(&ticks(now.checked_add(100000)?)?.to_le_bytes());
        buf[40..48].copy_from_slice(&sequence.to_le_bytes());
        if *until > now {
            if *until - now > 40000 {
                return None;
            }
            buf[58] = 16;
            buf[96..104].copy_from_slice(&ticks(*until)?.to_le_bytes())
        } else {
            buf[60] = 16
        }
        return Some(buf);
    }
    let Event::Move {
        packet: p,
        deadline,
        buttons: d,
    } = event
    else {
        buf[24..32].copy_from_slice(&ticks(now.checked_add(100000)?)?.to_le_bytes());
        return matches!(event, Event::Neutral).then_some(&buf[..40]);
    };
    if *deadline <= now {
        return None;
    }
    buf[5] = 1;
    buf[7] = if p.hint == 500 { 255 } else { p.hint as u8 };
    buf[24..32].copy_from_slice(&ticks(*deadline)?.to_le_bytes());
    let (x, b, t) = p.report();
    buf[32..34].copy_from_slice(&x.to_le_bytes());
    buf[34] = b;
    buf[35] = t;
    // Filter expired edges at consumption, including time spent waiting for the writer.
    let mut d = d.clone();
    if d.held != 0 && d.until <= now {
        d.cancel |= d.held;
        d.held = 0;
        d.until = 0;
        d.begins = 0;
    }
    for (i, end) in d.ends.iter_mut().enumerate() {
        if *end <= now {
            d.pulses &= !(1 << if i < 10 { i } else { i + 2 });
            *end = 0;
        }
    }
    if d.held | d.cancel | d.pulses == 0 {
        return Some(&buf[..40]);
    }
    buf[4] = 5;
    buf[6] = 3;
    buf[40..48].copy_from_slice(&sequence.to_le_bytes());
    buf[48..56].copy_from_slice(&ticks(d.until)?.to_le_bytes());
    for (i, mask) in [d.held, d.pulses, d.cancel, d.begins].iter().enumerate() {
        buf[56 + 2 * i..58 + 2 * i].copy_from_slice(&mask.to_le_bytes())
    }
    for (i, end) in d.ends.iter().enumerate() {
        buf[64 + 8 * i..72 + 8 * i].copy_from_slice(&ticks(*end)?.to_le_bytes())
    }
    Some(buf)
}

#[cfg(windows)]
pub(crate) use crate::windows::Signal;
use std::{io, sync::Mutex};
#[cfg(not(windows))]
pub(crate) struct Signal(
    std::sync::mpsc::SyncSender<()>,
    Mutex<std::sync::mpsc::Receiver<()>>,
);
#[cfg(not(windows))]
impl Signal {
    pub(crate) fn new() -> io::Result<Self> {
        let (tx, rx) = std::sync::mpsc::sync_channel(1);
        Ok(Self(tx, Mutex::new(rx)))
    }
    pub(crate) fn notify(&self) -> io::Result<()> {
        match self.0.try_send(()) {
            Err(std::sync::mpsc::TrySendError::Disconnected(_)) => {
                Err(io::ErrorKind::BrokenPipe.into())
            }
            _ => Ok(()),
        }
    }
    pub(crate) fn wait(&self, ms: u32) -> io::Result<bool> {
        Ok(self
            .1
            .lock()
            .unwrap()
            .recv_timeout(std::time::Duration::from_millis(ms.into()))
            .is_ok())
    }
}
#[derive(Default)]
struct Pending {
    barrier: bool,
    revision: u64,
    latest: Option<Event>,
    closed: bool,
}
pub struct Mailbox {
    pending: Mutex<Pending>,
    signal: Signal,
}
impl Mailbox {
    pub fn new() -> io::Result<Self> {
        Ok(Self {
            pending: Mutex::default(),
            signal: Signal::new()?,
        })
    }
    pub fn publish(&self, mut e: Event) -> io::Result<()> {
        let mut p = self.pending.lock().unwrap();
        if p.closed {
            return Err(io::ErrorKind::BrokenPipe.into());
        }
        match &mut e {
            Event::Ignore | Event::Proof => return Ok(()),
            Event::Neutral => {
                p.latest = None;
                p.revision += 1;
                p.barrier = true
            }
            Event::IdleMenu { .. } => {
                p.revision += 1;
                p.latest = Some(e)
            }
            Event::Move { buttons: new, .. } => {
                if let Some(Event::Move { buttons: old, .. }) = p.latest.take() {
                    // Preserve pending edges only for surviving ownership. Never renew a tap.
                    new.begins |= old.begins & new.held & !new.cancel;
                    for i in 0..14 {
                        let bit = 1 << if i < 10 { i } else { i + 2 };
                        let combined = new.held | new.pulses | bit;
                        if combined & 3 != 3
                            && combined & 12 != 12
                            && old.pulses & bit != 0
                            && (new.held | new.cancel | new.pulses) & bit == 0
                        {
                            new.ends[i] = old.ends[i];
                            new.pulses |= bit
                        }
                    }
                    new.cancel |= old.cancel;
                }
                p.latest = Some(e)
            }
        }
        drop(p);
        self.signal.notify()
    }
    pub fn close(&self) -> io::Result<()> {
        let mut p = self.pending.lock().unwrap();
        if p.closed {
            return Ok(());
        }
        p.revision += 1;
        p.latest = None;
        p.barrier = true;
        p.closed = true;
        drop(p);
        self.signal.notify()
    }
    // Exactly one consumer. The sink owns any potentially blocking I/O.
    pub fn writer(&self, mut sink: impl FnMut(Event) -> io::Result<()>) -> io::Result<()> {
        self.tracked_writer(|e, _| sink(e))
    }
    pub(crate) fn revision(&self) -> u64 {
        self.pending.lock().unwrap().revision
    }
    pub(crate) fn tracked_writer(
        &self,
        mut sink: impl FnMut(Event, u64) -> io::Result<()>,
    ) -> io::Result<()> {
        loop {
            let (event, revision) = {
                let mut p = self.pending.lock().unwrap();
                let event = if std::mem::take(&mut p.barrier) {
                    Some(Event::Neutral)
                } else if p.closed {
                    return Ok(());
                } else {
                    p.latest.take()
                };
                (event, p.revision)
            };
            if let Some(e) = event {
                sink(e, revision)?
            } else {
                self.signal.wait(150)?;
            }
        }
    }
}
