// The Host process owns the device. Pipe status is a completed report, never
// an acknowledgement of a queued write. Keep mappings local to one process.
use crate::{ipc, receiver::Event};
use std::{
    io::{self, Read, Write},
    process::Child,
    time::{Duration, Instant},
};
#[cfg(unix)]
pub type Pipe = std::os::unix::net::UnixStream;
#[cfg(windows)]
pub use crate::windows::Pipe;
#[cfg(unix)]
pub fn clock() -> (i64, i64) {
    let t = rustix::time::clock_gettime(rustix::time::ClockId::Monotonic);
    (t.tv_sec * 1000000 + t.tv_nsec / 1000, 1000000000)
}
#[cfg(windows)]
pub use crate::windows::clock;

pub fn connect(name: &str, owner: &mut Child) -> io::Result<Pipe> {
    let suffix = name
        .strip_prefix("DriveBench-")
        .ok_or(io::ErrorKind::InvalidInput)?;
    if suffix.len() != 32 || !suffix.bytes().all(|v| v.is_ascii_hexdigit()) {
        return Err(io::ErrorKind::InvalidInput.into());
    }
    let start = Instant::now();
    loop {
        if owner.try_wait()?.is_some() {
            return Err(io::ErrorKind::BrokenPipe.into());
        }
        #[cfg(unix)]
        let pipe = Pipe::connect(std::env::temp_dir().join(format!("CoreFxPipe_{name}")));
        #[cfg(windows)]
        let pipe = crate::windows::open_pipe(name, owner.id());
        match pipe {
            Ok(pipe) => {
                #[cfg(unix)]
                {
                    if rustix::net::sockopt::socket_peercred(&pipe)?
                        .pid
                        .as_raw_nonzero()
                        .get() as u32
                        != owner.id()
                    {
                        return Err(io::ErrorKind::PermissionDenied.into());
                    }
                }
                return Ok(pipe);
            }
            // The Unix reference Host can bind its socket just before listen().
            Err(e)
                if (e.kind() == io::ErrorKind::NotFound
                    || (cfg!(unix) && e.kind() == io::ErrorKind::ConnectionRefused))
                    && start.elapsed() < Duration::from_secs(10) =>
            {
                std::thread::sleep(Duration::from_millis(10))
            }
            Err(e) => return Err(e),
        }
    }
}
pub struct Process(pub Child);
impl Process {
    pub fn retire(&mut self) -> io::Result<()> {
        if self.0.try_wait()?.is_none() {
            if let Err(err) = self.0.kill() {
                if self.0.try_wait()?.is_none() {
                    return Err(err);
                }
            }
        }
        self.0.wait()?;
        Ok(())
    }
}
impl Drop for Process {
    fn drop(&mut self) {
        let _ = self.retire();
    }
}
#[derive(Debug)]
pub struct Completed {
    pub time: i64,
    pub seq: u64,
    pub epoch: u32,
    pub state: u8,
    pub real: bool,
    pub matched: bool,
    pub buttons: u16,
    pub axes: [u8; 4],
}
impl Completed {
    // The last four bytes are XInput's packet number, not a state field.
    pub(crate) fn matches_readback(&self, observed: &[u8]) -> bool {
        self.real && self.matched && observed.len() == 16
            && observed[..2] == self.buttons.to_le_bytes()
            && observed[2..4] == self.axes[2..]
            && observed[4..6] == self.axes[..2]
            && observed[6..12] == [0; 6]
    }

    pub fn read(reader: &mut impl Read, frequency: i64) -> io::Result<Self> {
        let mut b = [0; 40];
        reader.read_exact(&mut b)?;
        let bad = || io::Error::from(io::ErrorKind::InvalidData);
        let buttons = match &b[..4] {
            b"DBS1" if b[32..34] == [0, 0] => 0,
            b"DBS4" if b[32..34] == [1, 0] => 16,
            b"DBS5" => {
                let m = u16::from_le_bytes([b[32], b[33]]);
                if m & !16 == 0 || m & !0xf3ff != 0 || m & 3 == 3 || m & 12 == 12 {
                    return Err(bad());
                }
                m
            }
            _ => return Err(bad()),
        };
        let ticks = i64::from_le_bytes(b[8..16].try_into().unwrap());
        if b[28..30] == i16::MIN.to_le_bytes()
            || ticks <= 0
            || frequency <= 0
            || b[4] > 3
            || b[5] > 1
            || b[6] > 1
            || b[7] != 0
            || b[34..] != [0; 6]
        {
            return Err(bad());
        }
        Ok(Self {
            time: i64::try_from(ticks as i128 * 1000000 / frequency as i128).map_err(|_| bad())?,
            seq: u64::from_le_bytes(b[16..24].try_into().unwrap()),
            epoch: u32::from_le_bytes(b[24..28].try_into().unwrap()),
            state: b[4],
            real: b[5] != 0,
            matched: b[6] != 0,
            buttons,
            axes: b[28..32].try_into().unwrap(),
        })
    }
}
pub struct Writer<W> {
    sink: W,
    seq: u64,
    epoch: u32,
    buf: [u8; 176],
}
impl<W: Write> Writer<W> {
    pub fn new(sink: W) -> Self {
        Self {
            sink,
            seq: 0,
            epoch: 0,
            buf: [0; 176],
        }
    }
    pub fn send(&mut self, e: &Event, now: i64, freq: i64) -> io::Result<(u64, u32)> {
        self.tracked(e, now, freq, |_, _| {})
    }
    pub fn tracked(
        &mut self,
        e: &Event,
        now: i64,
        freq: i64,
        register: impl FnOnce(u64, u32),
    ) -> io::Result<(u64, u32)> {
        let invalid = || io::Error::from(io::ErrorKind::InvalidData);
        if matches!(e, Event::Neutral) {
            self.epoch = self.epoch.checked_add(1).ok_or_else(invalid)?
        }
        self.seq = self.seq.checked_add(1).ok_or_else(invalid)?;
        let bytes =
            ipc::encode(&mut self.buf, e, self.seq, self.epoch, now, freq).ok_or_else(invalid)?;
        register(self.seq, self.epoch);
        self.sink.write_all(bytes)?;
        Ok((self.seq, self.epoch))
    }
}

// A single process owns a sequence space. Never attribute an overwritten
// slot, a previous process or an acknowledgement of enqueue to Android.
#[derive(Debug, PartialEq)]
pub(crate) enum Observation {
    Expired,
    Neutral,
    Movement(u64),
    Unmapped,
}

pub struct History {
    menu: u64,
    slots: [(u64, u32, u32, u64); 256],
    latest: u64,
    observed: u64,
    epoch: u32,
}
impl Default for History {
    fn default() -> Self {
        Self {
            menu: 0,
            slots: [(0, 0, 0, 0); 256],
            latest: 0,
            observed: 0,
            epoch: 0,
        }
    }
}
impl History {
    pub fn register(&mut self, seq: u64, epoch: u32, e: &Event) {
        let (generation, input) = match e {
            Event::Move { packet, .. } => (packet.epoch, packet.seq),
            _ => (0, 0),
        };
        self.slots[seq as usize % 256] = (seq, epoch, generation, input);
        if matches!(e, Event::IdleMenu { .. }) {
            self.menu = seq;
        } else if matches!(e, Event::Neutral) {
            self.menu = 0;
        }
        self.latest = seq;
        self.epoch = epoch;
    }
    pub(crate) fn observe(&mut self, c: &Completed, generation: u32) -> io::Result<Observation> {
        Ok(match self.resolve(c, generation)? {
            Some(0) => Observation::Neutral,
            Some(seq) => Observation::Movement(seq),
            None if c.state == 2 && c.epoch == self.epoch && c.epoch != 0 => Observation::Expired,
            None => Observation::Unmapped,
        })
    }
    pub fn resolve(&mut self, c: &Completed, generation: u32) -> io::Result<Option<u64>> {
        if c.seq > self.latest || c.seq < self.observed {
            return Err(io::ErrorKind::InvalidData.into());
        }
        self.observed = c.seq;
        // The C# Host submits an idle barrier with sequence zero. Its status
        // deliberately retains the last movement sequence across a barrier.
        if c.state == 0
            && c.seq >= self.menu
            && c.epoch != 0
            && c.epoch == self.epoch
            && c.axes == [0; 4]
            && c.buttons == 0
        {
            return Ok(Some(0));
        }
        let (seq, epoch, g, input) = self.slots[c.seq as usize % 256];
        if seq == 0 || seq != c.seq || epoch != self.epoch || epoch != c.epoch {
            return Ok(None);
        }
        Ok(if input != 0 && g == generation && c.state == 1 {
            Some(input)
        } else {
            None
        })
    }
}

// The compatibility harness cannot select ViGEm. Its owner is independent of
// both blocking pipe operations and cannot replace a Host until it is reaped.
pub struct StatusSource {
    #[cfg(windows)]
    view: Option<crate::windows::StatusView>,
}
impl StatusSource {
    pub fn next(&self, pipe: &mut Pipe, freq: i64) -> io::Result<Option<Completed>> {
        #[cfg(windows)]
        if let Some(view) = &self.view {
            std::thread::sleep(Duration::from_millis(5));
            return Ok(view.snapshot(freq)?.map(|snapshot| snapshot.report));
        }
        Completed::read(pipe, freq).map(Some)
    }
}
pub fn dry_host(command: &mut std::process::Command) -> io::Result<(Process, Pipe, StatusSource)> {
    let mut nonce = [0; 16];
    getrandom::getrandom(&mut nonce).map_err(|_| io::ErrorKind::Other)?;
    let name = format!("DriveBench-{:032x}", u128::from_le_bytes(nonce));
    let source = StatusSource {
        #[cfg(windows)]
        view: match crate::windows::StatusView::create(&name) {
            Ok(v) => Some(v),
            Err(e) if e.kind() == io::ErrorKind::AlreadyExists => return Err(e),
            Err(_) => None,
        },
    };
    let mut process = Process(
        command
            .args([&name, "dry-run", "game-buttons-v3"])
            .spawn()?,
    );
    let stream = connect(&name, &mut process.0)?;
    Ok((process, stream, source))
}

#[cfg(test)]
mod rollover {
    use super::*;
    #[test]
    fn exhausted_writer_never_registers_or_writes_zero() {
        let mut w = Writer::new(Vec::new());
        w.seq = u64::MAX - 1;
        assert_eq!(w.send(&Event::Neutral, 1, 1000000).unwrap().0, u64::MAX);
        assert!(w
            .tracked(&Event::Neutral, 2, 1000000, |_, _| panic!("wrapped"))
            .is_err());
        assert_eq!(w.sink.len(), 40);
        assert_eq!(w.seq, u64::MAX);
    }
}
