mod common;
use common::*;
use drivebench_engine::{
    host::{self, Completed, Process, Writer},
    receiver::Event,
};
use std::{
    io,
    process::Command,
    sync::mpsc,
    thread,
    time::{Duration, Instant},
};
fn launch() -> (Process, host::Pipe) {
    let mut nonce = [0; 16];
    getrandom::getrandom(&mut nonce).unwrap();
    let name = format!("DriveBench-{:032x}", u128::from_le_bytes(nonce));
    let mut process = Process(
        Command::new("dotnet")
            .args([
                "../src/DriveBench.Host/bin/Release/net10.0-windows/DriveBench.Host.dll",
                &name,
                "dry-run",
                "game-buttons-v3",
            ])
            .spawn()
            .unwrap(),
    );
    let pipe = host::connect(&name, &mut process.0).unwrap();
    (process, pipe)
}
#[test]
fn actual_host() {
    let (child, pipe) = launch();
    exercise(child, pipe.try_clone().unwrap(), pipe);
}
fn native() -> (Process, std::process::ChildStdin, std::process::ChildStdout) {
    use std::process::Stdio;
    let mut child = Process(
        Command::new(env!("CARGO_BIN_EXE_native-host"))
            .arg("--dry-run")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .spawn()
            .unwrap(),
    );
    let tx = child.0.stdin.take().unwrap();
    let rx = child.0.stdout.take().unwrap();
    (child, tx, rx)
}
#[test]
fn native_host_same_trace() {
    let (child, tx, rx) = native();
    exercise(child, tx, rx);
}
fn exercise(mut child: Process, tx: impl io::Write, mut pipe: impl io::Read + Send + 'static) {
    let mut writer = Writer::new(tx);
    let (tx, rx) = mpsc::channel();
    let freq = host::clock().1;
    let reader = thread::spawn(move || {
        while let Ok(status) = Completed::read(&mut pipe, freq) {
            if tx.send(status).is_err() {
                break;
            }
        }
    });
    let wait = |epoch, buttons, steer| {
        let start = Instant::now();
        loop {
            let s = rx.recv_timeout(Duration::from_millis(500)).unwrap();
            assert!(!s.real && host::clock().0 - s.time < 150000);
            if s.epoch == epoch
                && s.buttons == buttons
                && i16::from_le_bytes([s.axes[0], s.axes[1]]) == steer
            {
                return s;
            }
            assert!(start.elapsed() < Duration::from_secs(2), "{s:?}")
        }
    };
    writer.send(&Event::Neutral, host::clock().0, freq).unwrap();
    let mut history = host::History::default();
    history.register(1, 1, &Event::Neutral);
    let idle = wait(1, 0, 0);
    assert_eq!(history.resolve(&idle, 2).unwrap(), Some(0));
    let mut r = ready();
    let sample = |e: Event| {
        let Event::Move {
            mut buttons,
            packet,
            ..
        } = e
        else {
            panic!()
        };
        let now = host::clock().0;
        if buttons.held != 0 {
            buttons.until = now + 50000
        }
        (
            Event::Move {
                packet,
                deadline: now + 190000,
                buttons,
            },
            now,
        )
    };
    let (hold, now) = sample(r.ingest(&packet(2, 2, 67, T, 1), T, true));
    writer.send(&hold, now, freq).unwrap();
    assert_eq!(wait(1, 4096, 1234).seq, 2);
    let (release, now) = sample(r.ingest(&packet(3, 2, 67, T, 2), T, true));
    writer.send(&release, now, freq).unwrap();
    assert_eq!(wait(1, 0, 1234).seq, 3);
    writer.send(&Event::Neutral, host::clock().0, freq).unwrap();
    history.register(4, 2, &Event::Neutral);
    let cleared = wait(2, 0, 0);
    assert_eq!(cleared.seq, 3);
    assert_eq!(history.resolve(&cleared, 3).unwrap(), Some(0));
    drop(writer);
    child.retire().unwrap();
    reader.join().unwrap();
    assert!(child.0.try_wait().unwrap().is_some());
    let (mut replacement, pipe) = launch();
    drop(pipe);
    replacement.retire().unwrap()
}
#[test]
fn malformed() {
    for b in [[0; 40], [255; 40]] {
        assert_eq!(
            Completed::read(&mut &b[..], 10000000).unwrap_err().kind(),
            io::ErrorKind::InvalidData
        )
    }
}
#[cfg(target_os = "linux")]
#[test]
fn stopped_host_is_reaped_before_replacement() {
    let (child, pipe) = launch();
    pipe.set_read_timeout(Some(Duration::from_secs(2))).unwrap();
    let tx = pipe.try_clone().unwrap();
    stop_test(child, tx, pipe)
}
#[cfg(target_os = "linux")]
#[test]
fn native_stall_is_reaped() {
    let (child, tx, rx) = native();
    stop_test(child, tx, rx)
}
#[cfg(target_os = "linux")]
fn stop_test(mut child: Process, tx: impl io::Write, mut pipe: impl io::Read) {
    let freq = host::clock().1;
    let mut writer = Writer::new(tx);
    writer.send(&Event::Neutral, host::clock().0, freq).unwrap();
    let mut last = Completed::read(&mut pipe, freq).unwrap();
    while last.epoch != 1 {
        last = Completed::read(&mut pipe, freq).unwrap();
    }
    rustix::process::kill_process(
        rustix::process::Pid::from_raw(child.0.id() as i32).unwrap(),
        rustix::process::Signal::STOP,
    )
    .unwrap();
    let mut r = drivebench_engine::receiver::Receiver::new(7, &[1; 32], 4, true);
    assert_eq!(r.completed(last.time, host::clock().0), Event::Ignore);
    std::thread::sleep(Duration::from_millis(155));
    assert_eq!(r.poll(host::clock().0), Event::Neutral);
    assert_eq!(r.mode(), drivebench_engine::receiver::Mode::Closed);
    child.retire().unwrap();
    assert!(child.0.try_wait().unwrap().is_some());
}
#[test]
fn output_confirmation() {
    let mut h = host::History::default();
    let mut r = ready();
    let e = r.ingest(&packet(2, 2, 67, T, 1), T, true);
    let mut c = Completed {
        time: T,
        seq: 2,
        epoch: 1,
        state: 1,
        real: false,
        matched: true,
        buttons: 4096,
        axes: [210, 4, 0, 0],
    };
    h.register(1, 1, &Event::Neutral);
    assert!(h.resolve(&c, 2).is_err());
    h.register(2, 1, &e);
    assert_eq!(h.resolve(&c, 2).unwrap(), Some(2));
    assert_eq!(h.resolve(&c, 3).unwrap(), None);
    h.register(3, 2, &Event::Neutral);
    assert_eq!(h.resolve(&c, 2).unwrap(), None);
    c.seq = 1;
    assert!(h.resolve(&c, 2).is_err());
}
#[test]
fn transport_scope() {
    use drivebench_engine::transport::Binding;
    let wifi = Binding {
        local: "127.0.0.1:0".parse().unwrap(),
        prefix: 24,
        usb_index: None,
    };
    let (listener, socket) = wifi.bind(0).unwrap();
    assert!(
        wifi.allows(listener.local_addr().unwrap()) && wifi.allows(socket.local_addr().unwrap())
    );
    assert!(!wifi.allows("127.0.1.2:49173".parse().unwrap()));
    let usb = Binding {
        local: "[fe80::1%4]:49174".parse().unwrap(),
        prefix: 64,
        usb_index: Some(4),
    };
    assert!(usb.allows("[fe80::2%4]:49173".parse().unwrap()));
    assert!(!usb.allows("[fe80::2%5]:49173".parse().unwrap()));
    assert!(!usb.allows(wifi.local));
    assert!(Binding {
        usb_index: Some(5),
        ..usb
    }
    .bind(0)
    .is_err());
}

#[test]
fn supervised_host_requires_parent_start_signal() {
    use std::process::Stdio;
    let child = Command::new(env!("CARGO_BIN_EXE_native-receiver"))
        .arg("--controller-dry")
        .stdin(Stdio::null())
        .output()
        .unwrap();
    assert!(!child.status.success());
    assert!(child.stdout.is_empty());
}
