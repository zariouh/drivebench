use crate::ipc::Signal;
use crossbeam_queue::ArrayQueue;
use std::{
    io,
    sync::{
        atomic::{AtomicBool, AtomicU64, Ordering},
        Mutex,
    },
};

pub struct Datagram {
    pub port: u16,
    pub data: [u8; 180],
    pub len: usize,
    pub received: i64,
}
pub struct Ring {
    queue: ArrayQueue<Datagram>,
    wake: Signal,
    pub overflow: AtomicU64,
    closed: AtomicBool,
}
impl Ring {
    pub fn new() -> io::Result<Self> {
        Ok(Self {
            queue: ArrayQueue::new(16),
            wake: Signal::new()?,
            overflow: AtomicU64::new(0),
            closed: AtomicBool::new(false),
        })
    }
    pub fn push(&self, data: &[u8], received: i64) -> io::Result<()> {
        self.push_from(data, received, 0)
    }
    pub fn push_from(&self, data: &[u8], received: i64, port: u16) -> io::Result<()> {
        if !matches!(data.len(), 88 | 96 | 180) {
            return Ok(());
        }
        let mut frame = Datagram {
            data: [0; 180],
            len: data.len(),
            port,
            received,
        };
        frame.data[..data.len()].copy_from_slice(data);
        if self.queue.push(frame).is_err() {
            self.overflow.fetch_add(1, Ordering::Relaxed);
            return Ok(());
        }
        self.wake.notify()
    }
    pub fn next(&self) -> io::Result<Option<Datagram>> {
        while !self.closed.load(Ordering::Acquire) {
            if let Some(d) = self.queue.pop() {
                return Ok(Some(d));
            }
            self.wake.wait(25)?;
        }
        Ok(None)
    }
    pub fn close(&self) -> io::Result<()> {
        self.closed.store(true, Ordering::Release);
        self.wake.notify()
    }
}
#[derive(Clone, Copy)]
pub struct Echo {
    pub seq: u64,
    pub sent: i64,
    pub epoch: u32,
    pub received: i64,
    pub admitted: i64,
    pub neutral: bool,
}
#[derive(Default)]
struct Lanes {
    pending: [Option<Echo>; 2],
    last: [i64; 2],
    closed: bool,
}
pub struct Replies {
    lanes: Mutex<Lanes>,
    wake: Signal,
}
impl Replies {
    pub fn new() -> io::Result<Self> {
        Ok(Self {
            lanes: Mutex::default(),
            wake: Signal::new()?,
        })
    }
    pub fn offer(&self, e: Echo) -> io::Result<()> {
        let mut lanes = self.lanes.lock().unwrap();
        let slot = &mut lanes.pending[e.neutral as usize];
        let wake = slot.is_none();
        *slot = Some(e);
        drop(lanes);
        if wake {
            self.wake.notify()?
        }
        Ok(())
    }
    pub fn next(&self, now: &impl Fn() -> i64) -> io::Result<Option<Echo>> {
        loop {
            let mut lanes = self.lanes.lock().unwrap();
            if lanes.closed {
                return Ok(None);
            }
            let time = now();
            if lanes.pending[1].is_some_and(|n| time - n.admitted >= 150000) {
                lanes.pending[1] = None
            }
            let lane = lanes.pending[1].is_some() as usize;
            let mut wait = 25;
            if let Some(e) = lanes.pending[lane] {
                let remaining = lanes.last[lane] + 25000 - time;
                if lanes.last[lane] == 0 || remaining <= 0 {
                    lanes.pending[lane] = None;
                    if lanes.pending[0].is_some_and(|old| old.seq <= e.seq) {
                        lanes.pending[0] = None
                    }
                    lanes.last[0] = time;
                    lanes.last[lane] = time;
                    return Ok(Some(e));
                }
                wait = ((remaining + 999) / 1000) as u32;
            }
            drop(lanes);
            self.wake.wait(wait)?;
        }
    }
    pub fn close(&self) -> io::Result<()> {
        self.lanes.lock().unwrap().closed = true;
        self.wake.notify()
    }
}
