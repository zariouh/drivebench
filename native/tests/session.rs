use drivebench_engine::receiver::Receiver;
mod common;
use common::*;
use drivebench_engine::{
    ipc,
    receiver::{Clock, Event, Mode},
};
#[test]
fn confidence() {
    let mut c = Clock::default();
    assert!(!c.sync(1, 1, 1, 19000));
    assert!(c.sync(100, 100, 100, 200));
    assert!(c.bound(10000201).is_none());
    assert!(!c.sync(300, 100000, 100000, 400));
    assert!(c.bound(400).is_none());
}
#[test]
fn recovery() {
    let mut r = ready();
    let mut bad = packet(2, 2, 67, T, 1);
    bad[16] ^= 1;
    assert_eq!(r.ingest(&bad, T, true), Event::Ignore);
    assert_eq!(
        r.ingest(&packet(2, 2, 67, T - 40000, 1), T, true),
        Event::Ignore
    );
    assert!(matches!(
        r.ingest(&packet(2, 2, 67, T, 1), T, true),
        Event::Move { .. }
    ));
    assert_eq!(r.ingest(&packet(2, 2, 67, T, 1), T, true), Event::Ignore);
    r.completed(T + 120000, T + 120000);
    assert_eq!(r.poll(T + 200000), Event::Neutral);
    assert_eq!(r.mode(), Mode::Recovering);
    assert_eq!(
        r.ingest(&packet(3, 3, 67, T + 199999, 1), T + 202000, true),
        Event::Ignore
    );
    assert_eq!(
        r.ingest(&packet(4, 3, 67, T + 204000, 1), T + 204000, false),
        Event::Ignore
    );
    let Event::Move { buttons, .. } = r.ingest(&packet(5, 3, 67, T + 206000, 1), T + 206000, true)
    else {
        panic!()
    };
    assert_eq!(buttons.held, 0);
    assert_eq!(
        r.ingest(&packet(6, 2, 16, T, 2), T + 207000, true),
        Event::Neutral
    );
    assert_eq!(r.mode(), Mode::Waiting);
}
#[test]
fn tap_and_loss() {
    let mut r = ready();
    for i in 0..2 {
        let mut b = packet(2 + i, 2, 67, T, 0);
        b[100..102].fill(0);
        sign(&mut b);
        let Event::Move { buttons, .. } = r.ingest(&b, T, true) else {
            panic!()
        };
        assert_eq!(buttons.pulses, if i == 0 { 4096 } else { 0 });
    }
    assert_eq!(r.completed(T + 150000, T + 150000), Event::Neutral);
    assert_eq!(r.mode(), Mode::Closed);
    assert_eq!(
        r.ingest(&packet(4, 2, 67, T + 150000, 1), T + 150000, true),
        Event::Ignore
    );
}
#[test]
fn csharp_host() {
    use std::{
        io::{BufRead, BufReader, Write},
        process::{Command, Stdio},
    };
    let mut child = Command::new("dotnet")
        .args(["oracle/bin/Release/net10.0/Oracle.dll", "--host"])
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .spawn()
        .unwrap();
    let mut reader = BufReader::new(child.stdout.take().unwrap());
    let mut line = String::new();
    reader.read_line(&mut line).unwrap();
    let freq = line.trim().parse().unwrap();
    let mut r = ready();
    for (i, event) in [
        Event::Neutral,
        r.ingest(&packet(2, 2, 67, T, 1), T, true),
        r.ingest(&packet(3, 2, 67, T, 2), T, true),
        r.close(),
    ]
    .iter()
    .enumerate()
    {
        let mut buf = [0; 176];
        let frame = ipc::encode(
            &mut buf,
            event,
            i as u64 + 1,
            if i == 3 { 2 } else { 1 },
            T,
            freq,
        )
        .unwrap();
        let stdin = child.stdin.as_mut().unwrap();
        for x in frame {
            write!(stdin, "{x:02x}").unwrap()
        }
        writeln!(stdin).unwrap();
    }
    drop(child.stdin.take());
    line.clear();
    reader.read_line(&mut line).unwrap();
    println!("{line}");
    assert!(child.wait().unwrap().success())
}
#[test]
fn mailbox() {
    use drivebench_engine::ipc::Mailbox;
    let m = Mailbox::new().unwrap();
    let mut r = ready();
    std::thread::scope(|scope| {
        let (tx, rx) = std::sync::mpsc::sync_channel(1);
        let (gate, resume) = std::sync::mpsc::sync_channel(1);
        let writer = &m;
        let task = scope.spawn(move || {
            writer.writer(|e| {
                let neutral = e == Event::Neutral;
                tx.send(e).unwrap();
                if neutral {
                    resume
                        .recv_timeout(std::time::Duration::from_secs(2))
                        .unwrap();
                }
                Ok(())
            })
        });
        m.publish(Event::Neutral).unwrap();
        assert_eq!(rx.recv().unwrap(), Event::Neutral);
        for seq in 2..=32 {
            m.publish(r.ingest(&packet(seq, 2, 67, T, 1), T, true))
                .unwrap();
        }
        gate.send(()).unwrap();
        let Event::Move {
            packet, buttons, ..
        } = rx.recv().unwrap()
        else {
            panic!()
        };
        assert_eq!(packet.seq, 32);
        assert_eq!(buttons.begins, 4096);
        m.close().unwrap();
        assert_eq!(rx.recv().unwrap(), Event::Neutral);
        gate.send(()).unwrap();
        task.join().unwrap().unwrap()
    })
}
#[test]
fn all_rates() {
    for rate in [60u32, 120, 240, 500] {
        let mut r = ready();
        for i in 0..6 {
            let now = T + i * 1000000 / i64::from(rate);
            let mut b = packet(i as u64 + 2, 2, 67, now, 1);
            b[44..48].copy_from_slice(&(if rate < 240 { 0 } else { rate }).to_le_bytes());
            sign(&mut b);
            assert!(matches!(r.ingest(&b, now, true), Event::Move { .. }));
        }
    }
}

#[test]
fn differential() {
    use std::{
        io::{BufRead, BufReader, Write},
        process::{Command, Stdio},
    };
    let mut child = Command::new("dotnet")
        .args(["oracle/bin/Release/net10.0/Oracle.dll", "--admission"])
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .spawn()
        .unwrap();
    let mut reader = BufReader::new(child.stdout.take().unwrap());
    let mut r = Receiver::new(7, &[1; 32], 4, true);
    for i in 0..8 {
        let a = T - 10000 + i * 1000;
        r.sync(a, a, a, a + 200);
    }
    let mut until = 0;
    let mut run = |now: i64, b: [u8; 180]| {
        r.completed(now, now);
        let event = r.ingest(&b, now, true);
        if event == Event::Proof {
            assert!(r.arm(now, false, true));
            until = now + 200000
        }
        if let Event::Move { deadline, .. } = event {
            until = deadline
        }
        if event == Event::Neutral {
            until = 0
        }
        let stdin = child.stdin.as_mut().unwrap();
        write!(stdin, "{now} ").unwrap();
        for x in b {
            write!(stdin, "{x:02x}").unwrap()
        }
        writeln!(stdin).unwrap();
        let mut line = String::new();
        reader.read_line(&mut line).unwrap();
        let ok = matches!(event, Event::Proof | Event::Move { .. });
        assert_eq!(
            line.trim(),
            format!(
                "{} {} {} {} {}",
                ok as u8,
                r.epoch(),
                until,
                (r.mode() == Mode::Driving) as u8,
                (r.mode() == Mode::Recovering) as u8
            ),
            "at {now}"
        );
    };
    run(T, packet(1, 1, 66, T, 0));
    for i in 2..=65 {
        let now = T + i * 2000;
        let mut b = packet(i as u64, 2, 67, now, 1);
        match i % 8 {
            0 => b[11] ^= 1,
            1 => b = packet(i as u64, 2, 67, now - 40000, 1),
            2 => b = packet(i as u64, 1, 67, now, 1),
            _ => {}
        }
        run(now, b)
    }
    run(T + 140000, packet(66, 2, 32, T, 0));
    run(T + 141000, packet(67, 3, 67, T + 139000, 1));
    run(T + 143000, packet(68, 3, 67, T + 143000, 3));
    run(T + 145000, packet(69, 2, 16, T, 4));
    drop(child.stdin.take());
    assert!(child.wait().unwrap().success())
}
#[test]
fn gyro_reacquire() {
    use drivebench_engine::control::{Backend, Commands};
    let mut r = Receiver::new(7, &[1; 32], 4, true);
    for i in 0..8 {
        let a = T - 10000 + i * 1000;
        r.sync(a, a, a, a + 200);
    }
    r.completed(T, T);
    assert_eq!(r.ingest(&packet(1, 1, 14, T, 0), T, true), Event::Proof);
    assert!(r.arm(T, true, true));
    let mut c = Commands::default();
    let host = Backend {
        ready: true,
        verified_neutral: true,
        real: false,
    };
    let mut command = |r: &mut Receiver, t, id, name: &str| {
        let v = serde_json::json!({"phone2":t,"phone3":t,"command":name,"request":id,"epoch":r.epoch()});
        c.reply(r, t, t, &v, host).unwrap()
    };
    assert_eq!(command(&mut r, T + 1000, 1, "posture-stop"), Event::Neutral);
    command(&mut r, T + 2000, 2, "posture-arm");
    assert_eq!(r.mode(), Mode::Waiting);
    assert_eq!(
        r.ingest(&packet(2, 3, 142, T + 4000, 0), T + 4000, true),
        Event::Proof
    );
    command(&mut r, T + 5000, 3, "posture-arm");
    assert_eq!(r.mode(), Mode::Driving)
}
#[test]
fn legacy_and_generation() {
    let mut r = ready();
    let p = packet(2, 2, 67, T, 1);
    assert!(matches!(r.ingest(&p, T, true), Event::Move { .. }));
    let mut v4 = [0; 96];
    v4[..72].copy_from_slice(&p[..72]);
    v4[4] = 4;
    v4[16] = 3;
    v4[72..80].copy_from_slice(&T.to_le_bytes());
    sign(&mut v4);
    let Event::Move { buttons, .. } = r.ingest(&v4, T, true) else {
        panic!()
    };
    assert_eq!(buttons.cancel, 0xf3ff);
    assert_eq!(buttons.pulses, 16);
    let mut newer = packet(4, 2, 67, T, 3);
    let Event::Move { buttons, .. } = r.ingest(&newer, T, true) else {
        panic!()
    };
    assert_eq!(buttons.held, 0);
    newer[76] = 1;
    newer[16] = 5;
    sign(&mut newer);
    let Event::Move { buttons, .. } = r.ingest(&newer, T, true) else {
        panic!()
    };
    assert_eq!(buttons.begins, 4096);
}
#[test]
fn silence_timeout() {
    let mut r = ready();
    for n in 1..=12 {
        let now = T + n * 100000;
        r.completed(now, now);
        r.poll(now);
        if n == 2 {
            assert_eq!(r.mode(), Mode::Recovering)
        }
    }
    assert_eq!(r.mode(), Mode::Closed)
}

#[test]
fn idle_menu_does_not_arm_or_replay() {
    let mut r = Receiver::new(7, &[1; 32], 4, true);
    for i in 0..8 {
        let a = T - 10000 + i * 1000;
        assert!(r.sync(a, a, a, a + 200));
    }
    r.completed(T, T);
    let mut b = packet(1, 1, 74, T, 0);
    b[88..90].fill(0);
    sign(&mut b);
    let action = r.ingest(&b, T, true);
    assert!(matches!(action,Event::IdleMenu{proof:false,until} if until>T));
    let mut buf = [0; 176];
    let bytes = ipc::encode(&mut buf, &action, 2, 1, T, 10000000).unwrap();
    assert_eq!(&bytes[4..7], &[5, 0, 4]);
    assert_eq!(bytes[58], 16);
    assert!(!r.arm(T, true, true));
    b[16] = 2;
    sign(&mut b);
    assert_eq!(r.ingest(&b, T, true), Event::Ignore);
    let cancel = r.ingest(&packet(3, 1, 2, T, 0), T, true);
    assert!(matches!(cancel, Event::IdleMenu { until: 0, .. }));
    assert_eq!(
        ipc::encode(&mut buf, &cancel, 3, 1, T, 10000000).unwrap()[60],
        16
    );
    assert_eq!(r.mode(), Mode::Waiting);
}
#[test]
fn ingress_bounds_and_feedback_priority() {
    use drivebench_engine::ingress::{Echo, Replies, Ring};
    use std::sync::atomic::Ordering;
    let q = Ring::new().unwrap();
    q.push(&[0; 181], T).unwrap();
    for i in 0..17 {
        q.push_from(&[i; 96], T + i as i64, 123).unwrap()
    }
    assert_eq!(q.overflow.load(Ordering::Relaxed), 1);
    for i in 0..16 {
        let d = q.next().unwrap().unwrap();
        assert_eq!((d.port, d.data[0], d.received), (123, i, T + i as i64))
    }
    q.close().unwrap();
    assert!(q.next().unwrap().is_none());
    let feedback = Replies::new().unwrap();
    let e = Echo {
        seq: 1,
        neutral: false,
        epoch: 1,
        sent: T,
        received: T,
        admitted: T,
    };
    feedback.offer(e).unwrap();
    feedback
        .offer(Echo {
            seq: 2,
            neutral: true,
            ..e
        })
        .unwrap();
    assert_eq!(feedback.next(&|| T).unwrap().unwrap().seq, 2);
    feedback
        .offer(Echo {
            seq: 3,
            neutral: true,
            ..e
        })
        .unwrap();
    feedback
        .offer(Echo {
            seq: 4,
            admitted: T + 150000,
            ..e
        })
        .unwrap();
    assert_eq!(feedback.next(&|| T + 150000).unwrap().unwrap().seq, 4);
    feedback.close().unwrap();
    assert!(feedback.next(&|| T).unwrap().is_none());
}

#[test]
fn dpad_replacement_preserves_valid_mask() {
    let mut r = ready();
    let m = ipc::Mailbox::new().unwrap();
    let mut tap = packet(2, 2, 67, T, 0);
    tap[80..82].fill(0);
    sign(&mut tap);
    let mut held = packet(3, 2, 67, T + 10, 0);
    held[72] = 2;
    held[112] = 1;
    sign(&mut held);
    m.publish(r.ingest(&tap, T, true)).unwrap();
    m.publish(r.ingest(&held, T + 10, true)).unwrap();
    let mut seen = false;
    m.writer(|e| {
        if let Event::Move { buttons, .. } = e {
            assert_eq!(buttons.held, 2);
            assert_eq!(buttons.pulses, 0);
            assert_eq!(buttons.ends[0], 0);
            seen = true;
            m.close()?;
        }
        Ok(())
    })
    .unwrap();
    assert!(seen);
}

#[test]
fn regressing_publication_cancels_recent_tap() {
    let mut r = ready();
    r.ingest(&packet(2, 2, 67, T, 0), T, true);
    let mut b = packet(3, 2, 67, T + 2000, 0);
    b[74..76].copy_from_slice(&3000u16.to_le_bytes());
    b[100..102].copy_from_slice(&1000u16.to_le_bytes());
    sign(&mut b);
    let Event::Move { buttons, .. } = r.ingest(&b, T + 2000, true) else { panic!() };
    assert_eq!((buttons.pulses, buttons.cancel), (0, 0xf3ff));
}
