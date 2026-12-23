// One session, one connected UDP socket and one independent output consumer.
// All session decisions and mailbox publications serialize together. Never
// hold the session lock across network, TLS, driver or process operations.
use crate::{
    control::{self, Backend, Commands, Session, Tls},
    ipc::Mailbox,
    receiver::{Event, Mode},
};
use crate::host::Observation;
use std::sync::atomic::{AtomicU64, Ordering};
use std::{io, net::UdpSocket, sync::Mutex, time::Duration};
// Only the supervisor changes generation. The reader updates reports after
// verification. Copy all three together so a new PID cannot inherit old output.
struct Display {
    pid: u32,
    attempt: u8, // 1 initial, 2/3 automatic replacement, 4 awaiting manual retry
    failure: u8,
    report: [u8; 56],
}
impl Display {
    fn starting(attempt: u8, failure: u8) -> Self {
        Self {
            pid: 0,
            attempt,
            failure,
            report: [0; 56],
        }
    }
}
pub struct Pipeline<'a> {
    state: Mutex<(Session<'a>, Backend, Commands)>,
    history: Mutex<crate::host::History>,
    applied: AtomicU64,
    stopping: std::sync::atomic::AtomicBool,
    terminal: std::sync::atomic::AtomicU8,
    release_pending: std::sync::atomic::AtomicBool,
    written_revision: AtomicU64,
    neutral_revision: AtomicU64,
    awaiting_idle: AtomicU64,
    display: Mutex<Display>,
    restart: std::sync::atomic::AtomicBool,
    pub capture: Option<crate::capture::Capture>,
    pub mailbox: Mailbox,
}
impl<'a> Pipeline<'a> {
    pub fn new(session: Session<'a>) -> io::Result<Self> {
        let mailbox = Mailbox::new()?;
        mailbox.publish(Event::Neutral)?;
        Ok(Self {
            capture: None,
            display: Mutex::new(Display::starting(1, 0)),
            restart: Default::default(),
            state: Mutex::new((session, Backend::default(), Commands::default())),
            mailbox,
            history: Mutex::default(),
            applied: AtomicU64::new(0),
            stopping: Default::default(),
            terminal: Default::default(),
            release_pending: Default::default(),
            written_revision: AtomicU64::new(0),
            neutral_revision: AtomicU64::new(0),
            awaiting_idle: AtomicU64::new(0),
        })
    }
    pub fn shutdown(&self) -> io::Result<()> {
        let mut state = self.state.lock().unwrap();
        state.0.input.close();
        // close seals the mailbox and advances its revision exactly once.
        // No observer of stopping can see an earlier open revision.
        let result = self.mailbox.close();
        self.stopping.store(true, Ordering::Release);
        result
    }
    pub fn status(&self, host: Backend, completion: i64, now: i64) -> io::Result<()> {
        let mut guard = self.state.lock().unwrap();
        let (s, previous, _) = &mut *guard;
        let action = if previous.ready && !host.ready {
            s.input.close()
        } else {
            s.input.completed(completion, now)
        };
        *previous = host;
        if s.input.mode() == Mode::Closed {
            return self.mailbox.close();
        }
        self.mailbox.publish(action)
    }
    fn publish(&self, action: Event, host: &mut Backend) -> io::Result<()> {
        if matches!(action, Event::Neutral | Event::Move { .. } | Event::IdleMenu { .. }) {
            host.verified_neutral = false
        }
        if matches!(action, Event::Neutral) {
            self.applied.store(0, Ordering::Relaxed)
        }
        self.mailbox.publish(action)
    }
    fn watchdog(&self, now: impl Fn() -> i64) -> io::Result<bool> {
        let mut guard = self.state.lock().unwrap();
        let r = &mut guard.0.input;
        let action = r.poll(now());
        if r.mode() == Mode::Closed {
            self.mailbox.close()?;
            return Ok(false);
        }
        self.publish(action, &mut guard.1)?;
        Ok(true)
    }
    pub fn output(&self, sink: impl io::Write) -> io::Result<()> {
        let mut writer = crate::host::Writer::new(sink);
        let result = self.mailbox.tracked_writer(|e, revision| {
            let (now, freq) = crate::host::clock();
            writer.tracked(&e, now, freq, |seq, epoch| {
                let mut h = self.history.lock().unwrap();
                h.register(seq, epoch, &e);
                self.written_revision.store(revision, Ordering::Relaxed)
            })?;
            Ok(())
        });
        if result.is_err() {
            self.shutdown()?
        }
        result
    }
    fn observe(&self, c: &crate::host::Completed, real: bool, clock: impl FnOnce() -> i64) -> io::Result<()> {
        let mut guard = self.state.lock().unwrap();
        let now = clock();
        let (session, backend, _) = &mut *guard;
        let r = &mut session.input;
        let revision = self.mailbox.revision();
        let applied = {
            let mut h = self.history.lock().unwrap();
            let mapped = h.observe(c, r.epoch());
            if self.written_revision.load(Ordering::Relaxed) != revision {
                mapped.map(|_| Observation::Unmapped)
            } else {
                if matches!(mapped, Ok(Observation::Neutral)) {
                    self.awaiting_idle.store(0, Ordering::Release);
                }
                mapped
            }
        };
        if applied.is_err() || c.real != real || real && !c.matched || c.state == 3 {
            r.close();
            self.mailbox.close()?;
            return Err(io::ErrorKind::InvalidData.into());
        }
        if matches!(applied, Ok(Observation::Neutral)) && c.time <= now && now - c.time < 150000 {
            self.neutral_revision.store(revision, Ordering::Release);
        }
        r.completed(c.time, now);
        if r.mode() == Mode::Closed {
            return self.mailbox.close();
        }
        let value = applied?;
        *backend = Backend {
            real,
            ready: true,
            verified_neutral: value == Observation::Neutral,
        };
        if value == Observation::Expired && r.mode() == Mode::Driving {
            // Fresh input may have crossed the prior deadline in transit.
            // Only a new barrier and post-challenge input can resume driving.
            return self.publish(r.suspend(now), backend);
        }
        let seq = match value {
            Observation::Movement(seq) => seq,
            _ => 0,
        };
        self.applied.store(seq, Ordering::Relaxed);
        Ok(())
    }
    /// Run one authenticated session. No live backend is selectable here.
    pub fn run_dry(
        &self,
        tls: &mut Tls,
        socket: &UdpSocket,
        command: &mut std::process::Command,
    ) -> io::Result<()> {
        let (process, mut pipe, source) = crate::host::dry_host(command)?;
        let tx = pipe.try_clone()?;
        self.supervise_dry(tls, socket, process, tx, move |freq| {
            source.next(&mut pipe, freq)
        })
    }

    // Private inherited handles give this pair a dedicated, bidirectional
    // binary channel. No WPF dispatcher, relay, shared name or status polling.
    pub fn run_native_dry(
        &self,
        tls: &mut Tls,
        socket: &UdpSocket,
        command: &mut std::process::Command,
    ) -> io::Result<()> {
        use std::process::Stdio;
        let mut process = crate::host::Process(
            command
                .arg("--dry-run")
                .stdin(Stdio::piped())
                .stdout(Stdio::piped())
                .spawn()?,
        );
        let tx = process.0.stdin.take().unwrap();
        let mut rx = process.0.stdout.take().unwrap();
        self.supervise_dry(tls, socket, process, tx, move |freq| {
            crate::host::Completed::read(&mut rx, freq).map(Some)
        })
    }

    fn supervise_dry(
        &self,
        tls: &mut Tls,
        socket: &UdpSocket,
        mut process: crate::host::Process,
        tx: impl io::Write + Send,
        mut receive: impl FnMut(i64) -> io::Result<Option<crate::host::Completed>> + Send,
    ) -> io::Result<()> {
        use crate::host::clock;
        use std::{net::Shutdown, thread, time::Instant};
        #[cfg(windows)]
        let _job = crate::windows::contain(&process.0)?;
        let peer = tls.sock.peer_addr()?;
        let (_, freq) = clock();
        let abort = tls.sock.try_clone()?;
        let done = std::sync::atomic::AtomicBool::new(false);
        let mut tx = tx;
        thread::scope(|scope| {
            let writer = scope.spawn(|| self.output(&mut tx));
            let reader = scope.spawn(|| {
                let result = (|| -> io::Result<()> {
                    loop {
                        if done.load(Ordering::Acquire) {
                            return Err(io::ErrorKind::BrokenPipe.into());
                        }
                        let Some(c) = receive(freq)? else {
                            continue;
                        };
                        self.observe(&c, false, || clock().0)?;
                        if self.state.lock().unwrap().0.input.mode() == Mode::Closed
                            && self.confirmed()
                        {
                            return Ok(());
                        }
                    }
                })();
                self.shutdown()?;
                result
            });
            let start = Instant::now();
            let network = scope.spawn(move || {
                while !self.confirmed() {
                    if self.state.lock().unwrap().0.input.mode() == Mode::Closed
                        || start.elapsed() >= Duration::from_secs(2)
                    {
                        self.shutdown()?;
                        return Err(io::ErrorKind::TimedOut.into());
                    }
                    thread::sleep(Duration::from_millis(2));
                }
                thread::scope(|workers| {
                    let udp = workers.spawn(|| {
                        let result = self.run_udp(socket, || clock().0, peer, false);
                        self.shutdown()?;
                        result
                    });
                    let control = self.control_worker(tls, || clock().0);
                    udp.join().unwrap()?;
                    control
                })
            });
            let supervision = (|| -> io::Result<()> {
                loop {
                    if process.0.try_wait()?.is_some() {
                        return Err(io::ErrorKind::BrokenPipe.into());
                    }
                    if !self.watchdog(|| clock().0)? {
                        break;
                    }
                    thread::sleep(Duration::from_millis(5));
                }
                let end = Instant::now() + Duration::from_millis(150);
                while !self.confirmed() && Instant::now() < end && !reader.is_finished() {
                    thread::sleep(Duration::from_millis(2));
                }
                if !self.confirmed() {
                    return Err(io::ErrorKind::TimedOut.into());
                }
                Ok(())
            })();
            let _ = self.shutdown();
            let _ = abort.shutdown(Shutdown::Both);
            done.store(true, Ordering::Release);
            process.retire()?;
            supervision?;
            writer.join().unwrap()?;
            reader.join().unwrap()?;
            network.join().unwrap()
        })
    }
    pub fn confirmed(&self) -> bool {
        self.neutral_revision.load(Ordering::Acquire) == self.mailbox.revision()
    }
    pub fn udp_worker(&self, socket: &UdpSocket, now: impl Fn() -> i64 + Sync) -> io::Result<()> {
        let result = socket
            .peer_addr()
            .and_then(|peer| self.run_udp(socket, now, peer, true));
        self.shutdown()?;
        result
    }
    fn run_udp(
        &self,
        socket: &UdpSocket,
        now: impl Fn() -> i64 + Sync,
        peer: std::net::SocketAddr,
        monitor: bool,
    ) -> io::Result<()> {
        use crate::ingress::{Echo, Replies, Ring};
        let mut pinned = socket.peer_addr().ok();
        let destination = std::sync::atomic::AtomicU16::new(pinned.map_or(0, |v| v.port()));
        let same_peer = |mut remote: std::net::SocketAddr| {
            remote.set_port(peer.port());
            remote == peer
        };
        if pinned.is_some_and(|addr| !same_peer(addr)) {
            return Err(io::ErrorKind::PermissionDenied.into());
        }
        socket.set_read_timeout(Some(Duration::from_millis(25)))?;
        socket.set_write_timeout(Some(Duration::from_millis(25)))?;
        let ring = Ring::new()?;
        let replies = Replies::new()?;
        let mut feedback = control::Feedback::new(&self.state.lock().unwrap().0);
        let stopped = std::sync::atomic::AtomicBool::new(false);
        let finish = || {
            stopped.store(true, Ordering::Release);
            let _ = ring.close();
            let _ = replies.close();
        };
        std::thread::scope(|scope| {
            let watch = monitor.then(|| {
                scope.spawn(|| {
                    let result = (|| -> io::Result<()> {
                        while !stopped.load(Ordering::Acquire) && self.watchdog(&now)? {
                            std::thread::sleep(Duration::from_millis(5));
                        }
                        Ok(())
                    })();
                    finish();
                    result
                })
            });
            let admission = scope.spawn(|| {
                let result = (|| -> io::Result<()> {
                    while let Some(d) = ring.next()? {
                        if pinned.is_some_and(|p| p.port() != d.port) {
                            continue;
                        }
                        let dequeued = if self.capture.is_some() { now() } else { 0 };
                        let mut guard = self.state.lock().unwrap();
                        let (s, host, _) = &mut *guard;
                        let time = now();
                        let r = &mut s.input;
                        let action = {
                            let mut decoded = 0;
                            let e = r.ingest_timed(
                                &d.data[..d.len],
                                time,
                                host.ready && host.verified_neutral,
                                self.capture.as_ref().map(|_| &mut decoded),
                            );
                            if let Some(trace) = &self.capture {
                                let accepted = matches!(
                                    e,
                                    Event::Move { .. }
                                        | Event::Proof
                                        | Event::IdleMenu { proof: true, .. }
                                );
                                trace.packet(
                                    &e,
                                    accepted,
                                    &d.data[..d.len],
                                    [d.received, dequeued, time, decoded, now()],
                                );
                            }
                            e
                        };
                        if r.mode() == Mode::Closed {
                            break;
                        }
                        let neutral =
                            matches!(action, Event::Proof | Event::IdleMenu { proof: true, .. });
                        let accepted = neutral || matches!(action, Event::Move { .. });
                        let epoch = r.epoch();
                        self.publish(action, host)?;
                        drop(guard);
                        if pinned.is_none() && neutral {
                            let mut from = peer;
                            from.set_port(d.port);
                            destination.store(from.port(), Ordering::Release);
                            pinned = Some(from);
                        }
                        if accepted && pinned.is_some() {
                            replies.offer(Echo {
                                seq: u64::from_le_bytes(d.data[16..24].try_into().unwrap()),
                                sent: i64::from_le_bytes(d.data[24..32].try_into().unwrap()),
                                epoch,
                                received: d.received,
                                admitted: time,
                                neutral,
                            })?;
                        }
                    }
                    Ok(())
                })();
                finish();
                result
            });
            let sender = scope.spawn(|| {
                let result = (|| -> io::Result<()> {
                    while let Some(e) = replies.next(&now)? {
                        let guard = self.state.lock().unwrap();
                        let (s, host, _) = &*guard;
                        let time = now();
                        let r = &s.input;
                        if r.epoch() != e.epoch
                            || time - e.admitted >= 150000
                            || r.mode()
                                != if e.neutral {
                                    Mode::Waiting
                                } else {
                                    Mode::Driving
                                }
                        {
                            continue;
                        }
                        let flags = (r.mode() == Mode::Driving) as u16
                            | ((host.ready as u16) << 1)
                            | ((r.synced(time) as u16) << 3);
                        let applied = self.applied.load(Ordering::Relaxed);
                        drop(guard);
                        let bytes = feedback
                            .encode(flags, e.seq, e.sent, e.received, now(), applied)
                            .ok_or(io::ErrorKind::InvalidData)?;
                        let mut target = peer;
                        target.set_port(destination.load(Ordering::Acquire));
                        socket.send_to(&bytes, target)?;
                    }
                    Ok(())
                })();
                finish();
                result
            });
            let result = (|| -> io::Result<()> {
                let mut buf = [0; 181];
                while !stopped.load(Ordering::Acquire) && !self.stopping.load(Ordering::Acquire) {
                    match socket.recv_from(&mut buf) {
                        Ok((n, addr)) if same_peer(addr) && addr.port() != 0 => {
                            ring.push_from(&buf[..n], now(), addr.port())?
                        }
                        Ok(_) => (),
                        Err(e)
                            if matches!(
                                e.kind(),
                                io::ErrorKind::TimedOut | io::ErrorKind::WouldBlock
                            ) || cfg!(windows) && e.raw_os_error() == Some(10040) => {}
                        Err(e) => return Err(e),
                    }
                }
                Ok(())
            })();
            finish();
            if let Some(watch) = watch {
                watch.join().unwrap()?;
            }
            admission.join().unwrap()?;
            sender.join().unwrap()?;
            result
        })
    }
    // An independent monitor must continue polling while TLS is blocked.
    pub fn control_worker(&self, tls: &mut Tls, now: impl Fn() -> i64) -> io::Result<()> {
        let result = self.run_control(tls, now);
        self.shutdown()?;
        result
    }
    fn run_control(&self, tls: &mut Tls, now: impl Fn() -> i64) -> io::Result<()> {
        let timeout = Some(Duration::from_secs(2));
        tls.sock.set_read_timeout(timeout)?;
        tls.sock.set_write_timeout(timeout)?;
        loop {
            let pc1 = now();
            control::write(tls, &serde_json::json!({"type":"tick","pc1":pc1}))?;
            let (reply, pc4) = control::read_at(tls, &now)?;
            let mut guard = self.state.lock().unwrap();
            let (s, host, commands) = &mut *guard;
            let r = &mut s.input;
            let terminal = self.terminal.load(Ordering::Acquire);
            if terminal != 0 {
                r.close();
                let snapshot = commands.snapshot(r, pc4, *host);
                drop(guard);
                let mut ack = snapshot.json();
                if terminal == 2 {
                    ack["closeCause"] = "receiverClosing".into();
                }
                control::write(tls, &ack)?;
                return Ok(());
            }
            if r.mode() == Mode::Closed {
                return Ok(());
            }
            let decision = now();
            let action = commands.decide(r, pc1, pc4, decision, &reply, *host)?;
            self.publish(action, host)?;
            let synced = r.synced(decision);
            let closed = r.mode() == Mode::Closed;
            let snapshot = commands.snapshot(r, decision, *host);
            let release = self.release_pending.swap(false, Ordering::AcqRel);
            drop(guard);
            if let Some(trace) = &self.capture {
                if let (Some(b), Some(c)) = (reply["phone2"].as_i64(), reply["phone3"].as_i64()) {
                    if b > 0 && c >= b {
                        trace.exchange([pc1, b, c, pc4]);
                    }
                }
            }
            let mut ack = snapshot.json();
            if release {
                ack["ready"] = false.into();
            }
            control::write(tls, &ack)?;
            if closed {
                return Ok(());
            }
            std::thread::sleep(Duration::from_millis(if synced { 100 } else { 5 }));
        }
    }
}

// Direct mode sends presentation snapshots only. The comparison harness
// retains the original managed HostConnection relay.
// Stdout is a private, redirected stream. Never print logs on this channel.
impl Pipeline<'_> {
    pub fn supervised(
        &self,
        tls: &mut Tls,
        socket: &UdpSocket,
        direct: Option<bool>,
    ) -> io::Result<()> {
        use crate::host::clock;
        use std::{
            io::{Read, Write},
            net::Shutdown,
            thread,
        };
        let abort = tls.sock.try_clone()?;
        let peer = tls.sock.peer_addr()?;
        let send = |bytes: &[u8]| -> io::Result<()> {
            let mut out = io::stdout().lock();
            out.write_all(bytes)?;
            out.flush()
        };
        let session = self.state.lock().unwrap().0.id;
        let frequency = clock().1;
        thread::scope(|scope| {
            let writer = scope.spawn(|| {
                if let Some(real) = direct {
                    let result = self.own_controller(real);
                    self.shutdown()?;
                    return result;
                }
                let mut frame = [0u8; 176];
                let mut envelope = [0u8; 202];
                envelope[..2].copy_from_slice(&[255, 2]);
                envelope[2..10].copy_from_slice(&session.to_le_bytes());
                let mut seq = 0u64;
                let result = self.mailbox.tracked_writer(|e, revision| {
                    seq = seq.checked_add(1).ok_or(io::ErrorKind::InvalidData)?;
                    let network = match &e {
                        Event::Move { packet, .. } => packet.seq,
                        _ => 0,
                    };
                    let bytes = crate::ipc::encode(&mut frame, &e, seq, 1, clock().0, frequency)
                        .ok_or(io::ErrorKind::InvalidData)?;
                    envelope[10..18].copy_from_slice(&network.to_le_bytes());
                    envelope[18..26].copy_from_slice(&revision.to_le_bytes());
                    envelope[26..26 + bytes.len()].copy_from_slice(bytes);
                    send(&envelope[..26 + bytes.len()])
                });
                if result.is_err() {
                    self.shutdown()?;
                }
                result
            });
            let udp = scope.spawn(|| {
                let result = self.run_udp(socket, || clock().0, peer, true);
                self.shutdown()?;
                result
            });
            let status = scope.spawn(|| {
                let result = (|| -> io::Result<()> {
                    let mut req = [0u8; 32];
                    let mut reset = 0u64;
                    req[..2].copy_from_slice(&[255, 1]);
                    let mut reply = [0u8; 25];
                    while !self.stopping.load(Ordering::Acquire) {
                        {
                            let guard = self.state.lock().unwrap();
                            let r = &guard.0.input;
                            let (seq, error) = r.telemetry(clock().0);
                            req[2] = match r.mode() {
                                Mode::Driving => 1,
                                Mode::Recovering => 2,
                                Mode::Closed => 3,
                                _ => 0,
                            };
                            req[3] = r.synced(clock().0) as u8;
                            req[4..8].copy_from_slice(&r.epoch().to_le_bytes());
                            req[8..16].copy_from_slice(&seq.to_le_bytes());
                            req[16..24].copy_from_slice(&error.to_le_bytes());
                            req[24..].copy_from_slice(&reset.to_le_bytes());
                        }
                        if direct.is_some() {
                            let mut msg = [0; 94];
                            msg[..32].copy_from_slice(&req);
                            msg[1] = 3;
                            msg[24..32].copy_from_slice(
                                &self.applied.load(Ordering::Relaxed).to_le_bytes(),
                            );
                            {
                                let display = self.display.lock().unwrap();
                                msg[32..88].copy_from_slice(&display.report);
                                msg[88..92].copy_from_slice(&display.pid.to_le_bytes());
                                msg[92] = display.attempt;
                                msg[93] = display.failure;
                            }
                            send(&msg)?;
                        } else {
                            send(&req)?;
                        }
                        io::stdin().read_exact(&mut reply)?;
                        if reply[0] & 8 != 0 {
                            self.terminal
                                .store(if reply[0] & 32 != 0 { 2 } else { 1 }, Ordering::Release);
                            self.shutdown()?;
                            let end = std::time::Instant::now() + Duration::from_millis(350);
                            while self.terminal.load(Ordering::Acquire) != 0
                                && std::time::Instant::now() < end
                            {
                                thread::sleep(Duration::from_millis(5));
                            }
                            break;
                        }
                        if direct.is_some() {
                            if reply[0] & 16 != 0 && self.display.lock().unwrap().attempt == 4 {
                                self.restart.store(true, Ordering::Release)
                            }
                            thread::sleep(Duration::from_millis(16));
                            continue;
                        }
                        let mut guard = self.state.lock().unwrap();
                        let (s, backend, _) = &mut *guard;
                        let current = u64::from_le_bytes(reply[17..25].try_into().unwrap())
                            == self.mailbox.revision();
                        let now = clock().0;
                        if reply[0] & 16 != 0 {
                            if reset == 0 {
                                self.release_pending.store(true, Ordering::Release);
                                let event = s.input.retire_output(now);
                                self.publish(event, backend)?;
                                reset = self.mailbox.revision();
                            }
                            *backend = Backend::default();
                        } else if reply[0] & 1 == 0 {
                            if backend.ready {
                                s.input.retire_output(now);
                                self.publish(Event::Neutral, backend)?;
                            }
                            *backend = Backend::default();
                        } else {
                            reset = 0;
                            let time = i64::from_le_bytes(reply[1..9].try_into().unwrap());
                            s.input.completed(time, now);
                            *backend = Backend {
                                ready: true,
                                real: reply[0] & 4 != 0,
                                verified_neutral: current && reply[0] & 2 != 0,
                            };
                        }
                        let applied = if current && backend.ready {
                            u64::from_le_bytes(reply[9..17].try_into().unwrap())
                        } else {
                            0
                        };
                        self.applied.store(applied, Ordering::Relaxed);
                        drop(guard);
                        thread::sleep(Duration::from_millis(10));
                    }
                    Ok(())
                })();
                self.shutdown()?;
                let _ = abort.shutdown(Shutdown::Both);
                result
            });
            let control = self.control_worker(tls, || clock().0);
            self.terminal.store(0, Ordering::Release);
            status.join().unwrap()?;
            writer.join().unwrap()?;
            udp.join().unwrap()?;
            control
        })
    }
}

// The presentation channel cannot grant authority or renew a deadline.
// Only this supervisor creates a Host. Join both pipe workers and reap the
// previous process before entering the next generation.
impl Pipeline<'_> {
    fn own_controller(&self, real: bool) -> io::Result<()> {
        let mut attempt = 1;
        while !self.stopping.load(Ordering::Acquire) {
            let mut healthy = false;
            let failure = match self.generation(real, &mut healthy) {
                Ok(code) => code,
                Err(err) if self.stopping.load(Ordering::Acquire) => return Err(err),
                Err(_) => 1,
            };
            if self.stopping.load(Ordering::Acquire) {
                break;
            }
            // RecoveryPolicy resets the budget after 30 s of verified progress.
            attempt = if healthy { 2 } else { attempt + 1 };
            {
                let mut guard = self.state.lock().unwrap();
                let (s, backend, _) = &mut *guard;
                if s.input.mode() == Mode::Closed {
                    break;
                }
                *backend = Backend::default();
                self.release_pending.store(true, Ordering::Release);
                self.publish(s.input.retire_output(crate::host::clock().0), backend)?;
                *self.history.lock().unwrap() = Default::default();
                self.awaiting_idle.store(0, Ordering::Release);
                self.neutral_revision.store(0, Ordering::Release);
                *self.display.lock().unwrap() = Display::starting(attempt, failure);
            }
            // Keep TLS and UDP alive, without output authority. Do not reset the
            // budget on a reconnecting Host until progress has been sustained.
            if attempt == 4 {
                while !self.restart.swap(false, Ordering::AcqRel) {
                    if self.stopping.load(Ordering::Acquire) {
                        return Ok(());
                    }
                    std::thread::sleep(Duration::from_millis(20));
                }
                attempt = 1;
                *self.display.lock().unwrap() = Display::starting(1, failure);
            } else {
                let retry = std::time::Instant::now() + Duration::from_secs(1);
                while std::time::Instant::now() < retry && !self.stopping.load(Ordering::Acquire) {
                    std::thread::sleep(Duration::from_millis(10))
                }
            }
        }
        Ok(())
    }
    fn generation(&self, real: bool, healthy: &mut bool) -> io::Result<u8> {
        use crate::host::{clock, Completed, Process};
        use std::{
            process::{Command, Stdio},
            sync::atomic::AtomicBool,
            thread,
            time::Instant,
        };
        let mut cmd = Command::new(std::env::current_exe()?);
        cmd.arg(if real {
            "--controller"
        } else {
            "--controller-dry"
        })
        .stdin(Stdio::piped())
        .stdout(Stdio::piped());
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            cmd.creation_flags(0x08000000);
        }
        if self.capture.is_some() {
            cmd.env("DRIVEBENCH_HOST_TIMING", "1");
        } else {
            cmd.env_remove("DRIVEBENCH_HOST_TIMING");
        }
        #[cfg(windows)]
        let spawn = self.capture.as_ref().map(|_| clock().0);
        let mut child = Process(cmd.spawn()?);
        let pipe = child.0.id();
        #[cfg(windows)]
        let _job = crate::windows::contain(&child.0)?;
        let mut tx = child.0.stdin.take().unwrap();
        // Only allow attachment after successful process containment.
        std::io::Write::write_all(&mut tx, b"DBH1")?;
        self.display.lock().unwrap().pid = child.0.id();
        let mut rx = child.0.stdout.take().unwrap();
        let stop = AtomicBool::new(false);
        let progress = AtomicU64::new(0);
        let first = AtomicU64::new(0);
        // One-shot startup gate. A cold device can take much longer than the
        // neutral frame's 100 ms lifetime. Timestamp it only after the Host
        // has completed its own idle report. This cannot authorize movement.
        let boot = crate::ipc::Signal::new()?;
        let stage = std::sync::atomic::AtomicU8::new(50);
        let freq = clock().1;
        thread::scope(|scope| {
            let writer = scope.spawn(|| {
                while !stop.load(Ordering::Acquire) && !boot.wait(100)? {}
                if stop.load(Ordering::Acquire) {
                    return Ok(());
                }
                let mut writer = crate::host::Writer::new(tx);
                let result = self
                    .mailbox
                    .tracked_writer(|e, rev| {
                        if stop.load(Ordering::Acquire) {
                            return Err(io::ErrorKind::Interrupted.into());
                        }
                        let mut start = 0;
                        let (seq, _) = writer.tracked(&e, clock().0, freq, |seq, epoch| {
                            let mut h = self.history.lock().unwrap();
                            h.register(seq, epoch, &e);
                            self.written_revision.store(rev, Ordering::Relaxed);
                            if matches!(e, Event::Neutral | Event::IdleMenu { .. }) {
                                self.awaiting_idle.store(clock().0 as u64, Ordering::Release);
                            }
                            drop(h);
                            if self.capture.is_some() {
                                start = clock().0;
                            }
                        })?;
                        if let Some(trace) = &self.capture {
                            trace.bridge(pipe, seq, &e, start, clock().0);
                        }
                        Ok(())
                    })
                    .map(|_| {
                        while !stop.load(Ordering::Acquire) {
                            thread::sleep(Duration::from_millis(1))
                        }
                    });
                result
            });
            let reader = scope.spawn(|| -> io::Result<()> {
                {
                    // Bounded startup-only markers precede fixed-size reports.
                    for expected in 51..=57 {
                        let mut marker = [0];
                        std::io::Read::read_exact(&mut rx, &mut marker)?;
                        if marker[0] != expected {
                            return Err(io::ErrorKind::InvalidData.into());
                        }
                        stage.store(expected, Ordering::Release);
                    }
                }
                let mut bytes = [0; 56];
                while !stop.load(Ordering::Acquire) {
                    std::io::Read::read_exact(&mut rx, &mut bytes[..40])?;
                    if real {
                        std::io::Read::read_exact(&mut rx, &mut bytes[40..])?;
                    }
                    let mut timing = [0u8; std::mem::size_of::<crate::capture::Stamps>()];
                    if self.capture.is_some() {
                        std::io::Read::read_exact(&mut rx, &mut timing)?;
                    }
                    let c = Completed::read(&mut &bytes[..], freq)?;
                    if real && !c.matches_readback(&bytes[40..]) {
                        return Err(io::ErrorKind::InvalidData.into());
                    }
                    let now = clock().0;
                    if c.time > now
                        || now - c.time >= 150000
                        || c.time < progress.load(Ordering::Acquire) as i64
                    {
                        return Err(io::ErrorKind::InvalidData.into());
                    }
                    let initial = first.load(Ordering::Relaxed) == 0;
                    if initial
                        && (c.epoch != 0
                            || c.seq != 0
                            || c.state != 0
                            || !c.matched
                            || c.buttons != 0
                            || c.axes != [0; 4])
                    {
                        return Err(io::ErrorKind::InvalidData.into());
                    }
                    self.observe(&c, real, || clock().0)?;
                    progress.store(c.time as u64, Ordering::Release);
                    if initial {
                        first.store(c.time as u64, Ordering::Release);
                        boot.notify()?;
                    }
                    self.display.lock().unwrap().report = bytes;
                    if let Some(trace) = &self.capture {
                        trace.output(
                            pipe,
                            &c,
                            std::array::from_fn(|i| {
                                i64::from_le_bytes(timing[8 * i..8 * i + 8].try_into().unwrap())
                            }),
                        );
                    }
                }
                Ok(())
            });
            let start = Instant::now();
            loop {
                let last = progress.load(Ordering::Acquire);
                if self.stopping.load(Ordering::Acquire) {
                    let end = Instant::now() + Duration::from_millis(150);
                    while !self.confirmed() && !reader.is_finished() && Instant::now() < end {
                        thread::sleep(Duration::from_millis(1))
                    }
                    break;
                }
                let began = first.load(Ordering::Acquire);
                if began != 0 && last.saturating_sub(began) >= 30_000_000 {
                    *healthy = true;
                }
                // Live epoch-zero probes cannot acknowledge a lost barrier.
                let pending = self.awaiting_idle.load(Ordering::Acquire);
                if reader.is_finished()
                    || writer.is_finished()
                    || pending != 0 && clock().0 - pending as i64 >= 150000
                    || if last == 0 {
                        start.elapsed() > Duration::from_secs(5)
                    } else {
                        clock().0 - last as i64 >= 150000
                    }
                {
                    break;
                }
                thread::sleep(Duration::from_millis(3))
            }
            stop.store(true, Ordering::Release);
            let _ = boot.notify();
            // Wake an idle writer even on an unexpected process exit.
            let _ = self.mailbox.publish(Event::Neutral);
            // Give EOF-driven neutral and unplug a short grace period.
            // A failed writer must never extend the progress watchdog.
            let last = progress.load(Ordering::Acquire);
            let grace_ms = if self.confirmed() || reader.is_finished() {
                30
            } else if writer.is_finished() && last != 0 {
                let age = clock().0.saturating_sub(last as i64);
                ((150000 - age).clamp(0, 30000) / 1000) as u64
            } else {
                0
            };
            let end = Instant::now() + Duration::from_millis(grace_ms);
            while Instant::now() < end && matches!(child.0.try_wait(), Ok(None)) {
                thread::sleep(Duration::from_millis(1))
            }
            let failure = match child
                .0
                .try_wait()
                .ok()
                .flatten()
                .and_then(|exit| exit.code())
            {
                Some(code @ 41..=45) => code as u8,
                _ if first.load(Ordering::Acquire) == 0 => stage.load(Ordering::Acquire),
                _ if reader.is_finished() => 58,
                _ if writer.is_finished() => 59,
                _ => 60,
            };
            if let Err(e) = child.retire() {
                self.shutdown()?;
                return Err(e);
            }
            let _ = reader.join().unwrap();
            #[cfg(windows)]
            if let (Some(trace), Some(at)) = (&self.capture, spawn) {
                trace.retired(&child.0, at);
            }
            let _ = writer.join().unwrap();
            Ok(failure)
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::host::Completed;
    mod fixture {
        use crate as drivebench_engine;
        include!("../tests/common/mod.rs");
    }
    use fixture::*;

    fn report(epoch: u32, state: u8, seq: u64) -> Completed {
        Completed {
            epoch, state, seq, real: false, matched: true, time: T + 11,
            axes: [0; 4], buttons: 0,
        }
    }

    fn registered(pipe: &Pipeline<'_>, epoch: u32, seq: u64, event: &Event) {
        pipe.history.lock().unwrap().register(seq, epoch, event);
        pipe.written_revision.store(pipe.mailbox.revision(), Ordering::Relaxed);
    }

    #[test]
    fn current_expiry_withdraws_once_and_requires_fresh_proof() {
        let mut trust = control::Trust::new(&[]);
        let pipe = Pipeline::new(Session::fixture(&mut trust, ready())).unwrap();
        registered(&pipe, 1, 1, &Event::Neutral);
        let expired = report(1, 2, 0);
        pipe.observe(&expired, false, || T + 12).unwrap();
        pipe.observe(&expired, false, || T + 13).unwrap();
        registered(&pipe, 2, 2, &Event::Neutral);
        pipe.observe(&expired, false, || T + 14).unwrap();
        {
            let mut guard = pipe.state.lock().unwrap();
            let r = &mut guard.0.input;
            assert_eq!((r.mode(), r.epoch()), (Mode::Recovering, 3));
            assert_eq!(r.ingest(&packet(3, 3, 67, T + 2000, 0), T + 2000, false), Event::Ignore);
        }
        let mut idle = report(2, 0, 0);
        idle.time = T + 2100;
        pipe.observe(&idle, false, || T + 2100).unwrap();
        let mut guard = pipe.state.lock().unwrap();
        assert!(guard.1.verified_neutral);
        let r = &mut guard.0.input;
        assert!(matches!(r.ingest(&packet(4, 3, 67, T + 3000, 0), T + 3000, true), Event::Move { .. }));
    }

    #[test]
    fn menu_requires_causal_idle_ack() {
        let mut trust = control::Trust::new(&[]);
        let mut r = crate::receiver::Receiver::new(7, &[1; 32], 4, true);
        for i in 0..8 {
            let t = T - 10000 + i * 1000;
            assert!(r.sync(t, t, t, t + 200));
        }
        let pipe = Pipeline::new(Session::fixture(&mut trust, r)).unwrap();
        registered(&pipe, 1, 1, &Event::Neutral);
        pipe.observe(&report(1, 0, 0), false, || T + 12).unwrap();
        let menu = Event::IdleMenu { until: T + 40000, proof: true };
        {
            let mut guard = pipe.state.lock().unwrap();
            assert_eq!(guard.0.input.ingest(&packet(1, 1, 66, T + 20, 0), T + 20, true), Event::Proof);
            pipe.publish(menu, &mut guard.1).unwrap();
            assert!(!guard.1.verified_neutral);
        }
        registered(&pipe, 1, 2, &Event::IdleMenu { until: T + 40000, proof: true });
        for (seq, buttons, expected) in [(0, 0, false), (2, 16, false), (2, 0, true)] {
            let mut c = report(1, 0, seq);
            c.buttons = buttons;
            pipe.observe(&c, false, || T + 30).unwrap();
            let mut guard = pipe.state.lock().unwrap();
            let neutral = guard.1.verified_neutral;
            assert_eq!(guard.0.input.arm(T + 31, false, neutral), expected);
        }
    }

    #[test]
    fn decision_time_follows_serialized_completion() {
        let mut r = ready();
        r.completed(T + 11, T + 11);
        let v = serde_json::json!({"request":0,"phone2":T,"phone3":T});
        Commands::default().decide(&mut r, T - 100, T + 10, T + 12, &v, Backend::default()).unwrap();
        assert_eq!(r.mode(), Mode::Driving);
        assert_eq!(r.completed(T + 14, T + 13), Event::Neutral);
        assert_eq!(r.mode(), Mode::Closed);
    }

    #[test]
    fn shutdown_requires_its_own_verified_barrier() {
        let mut trust = control::Trust::new(&[]);
        let pipe = Pipeline::new(Session::fixture(&mut trust, ready())).unwrap();
        registered(&pipe, 1, 1, &Event::Neutral);
        pipe.observe(&report(1, 0, 0), false, || T + 12).unwrap();
        assert!(pipe.confirmed());
        pipe.shutdown().unwrap();
        let sealed = pipe.mailbox.revision();
        assert!(pipe.stopping.load(Ordering::Acquire));
        assert!(!pipe.confirmed());
        pipe.shutdown().unwrap();
        assert_eq!(pipe.mailbox.revision(), sealed);
        registered(&pipe, 2, 2, &Event::Neutral);
        pipe.observe(&report(1, 0, 0), false, || T + 13).unwrap();
        assert!(!pipe.confirmed());
        let mut stale = report(2, 0, 0);
        stale.time = T - 150000;
        pipe.observe(&stale, false, || T + 14).unwrap();
        assert!(!pipe.confirmed());
        pipe.observe(&report(2, 0, 0), false, || T + 15).unwrap();
        assert!(pipe.confirmed());
    }

    #[test]
    fn native_readback_checks_all_axes_and_buttons_before_authority() {
        let mut c = report(1, 1, 2);
        c.real = true;
        c.buttons = 0x1000;
        c.axes = [7, 8, 9, 10];
        let mut observed = [0, 16, 9, 10, 7, 8, 0, 0, 0, 0, 0, 0, 4, 3, 2, 1];
        assert!(c.matches_readback(&observed));
        for i in 0..12 {
            observed[i] ^= 1;
            assert!(!c.matches_readback(&observed));
            observed[i] ^= 1;
        }
        c.matched = false;
        assert!(!c.matches_readback(&observed));
    }
}
