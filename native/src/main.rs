#![forbid(unsafe_code)]
use drivebench_engine::{Action, Decoder, Packet, Shadow};
use std::{
    net::UdpSocket,
    sync::{mpsc, Condvar, Mutex},
    thread,
    time::{Duration, Instant},
};

fn main() {
    let input = std::fs::read(
        std::env::args_os()
            .nth(1)
            .expect("expected C# oracle corpus"),
    )
    .unwrap();
    let decoder = Decoder::new(&[0; 32]);
    let mut rest = &input[..];
    let mut cases = Vec::new();
    while !rest.is_empty() {
        let size = rest[0] as usize;
        let (b, tail) = rest[1..].split_at(size);
        let result = decoder.decode(b);
        assert_eq!(result.is_some(), tail[0] != 0, "case {}", cases.len());
        if let Some(p) = result {
            assert_eq!(
                p.report(),
                (i16::from_le_bytes([tail[1], tail[2]]), tail[3], tail[4])
            );
        }
        cases.push(b);
        rest = &tail[5..];
    }
    assert_eq!(cases.len(), 2910);
    let start = Instant::now();
    let mut accepted = 0;
    for _ in 0..8 {
        for b in &cases {
            accepted += decoder.decode(std::hint::black_box(b)).is_some() as usize
        }
    }
    println!(
        "{} decodes, {accepted} accepted, {:?}",
        8 * cases.len(),
        start.elapsed()
    );
    let p = decoder.decode(cases[0]).unwrap();
    check_lease(p);
    check_holds(
        decoder
            .decode(*cases.iter().find(|b| b.len() == 180).unwrap())
            .unwrap(),
    );
    blocked_output(&decoder);
}

fn check_lease(p: Packet) {
    let mut s = Shadow::new(7, 1, 1);
    assert_eq!(s.admit(p, 1040001, 0), Action::Ignore);
    assert_eq!(s.admit(p, 1040000, 0), Action::Movement(p));
    assert_eq!(s.admit(p, 1040000, 0), Action::Ignore);
    assert!(!s.expire(1198999));
    assert!(s.expire(1199000));
    assert_eq!(
        s.admit(
            Packet {
                seq: 2,
                sent: 1200000,
                sample: 1200000,
                ..p
            },
            1200000,
            0
        ),
        Action::Ignore
    );
    let mut s = Shadow::new(7, 1, 1);
    assert_eq!(
        s.admit(
            Packet {
                epoch: 0,
                flags: 16,
                ..p
            },
            2000000,
            0
        ),
        Action::Neutral
    );
    assert_eq!(s.admit(p, 2000000, 0), Action::Ignore);
    assert_eq!(
        Packet {
            flags: 9,
            sensor_age: 200000,
            ..p
        }
        .deadline(1000000, 0),
        None
    );
}

// Isolated synthetic sockets, a fixed test key and a blocked mock writer.
// A loopback peer never receives authority to drive a real controller.
fn blocked_output(decoder: &Decoder) {
    use hmac::{Hmac, Mac};
    use sha2::Sha256;
    let rx = UdpSocket::bind("127.0.0.1:0").unwrap();
    let tx = UdpSocket::bind("127.0.0.1:0").unwrap();
    rx.connect(tx.local_addr().unwrap()).unwrap();
    tx.connect(rx.local_addr().unwrap()).unwrap();
    let limit = Duration::from_secs(2);
    rx.set_read_timeout(Some(limit)).unwrap();
    let slot = Mutex::new(None::<Packet>);
    let wake = Condvar::new();
    let (entered, blocked) = mpsc::sync_channel(1);
    let (release, resume) = mpsc::sync_channel(1);
    let (done, progress) = mpsc::sync_channel(1);
    let resume = Mutex::new(resume);
    thread::scope(|scope| {
        let output = scope.spawn(|| {
            let take = || {
                wake.wait_timeout_while(slot.lock().unwrap(), limit, |v| v.is_none())
                    .unwrap()
                    .0
                    .take()
                    .unwrap()
            };
            assert_eq!(take().seq, 1);
            entered.send(()).unwrap();
            resume.lock().unwrap().recv_timeout(limit).unwrap();
            assert_eq!(take().seq, 32);
        });
        let reader = scope.spawn(|| {
            let mut buf = [0u8; 181];
            let mut s = Shadow::new(7, 1, 4);
            for _ in 0..32 {
                let n = rx.recv(&mut buf).unwrap();
                let p = decoder.decode(&buf[..n]).unwrap();
                assert_eq!(s.admit(p, 1000000, 0), Action::Movement(p));
                *slot.lock().unwrap() = Some(p);
                wake.notify_one();
            }
            done.send(()).unwrap();
        });
        let mut b = [0u8; 96];
        b[..7].copy_from_slice(b"DRC1\x04\x01\x01");
        b[8] = 7;
        b[40] = 1;
        for i in [24, 32] {
            b[i..i + 8].copy_from_slice(&1000000i64.to_le_bytes())
        }
        for seq in 1..=32 {
            b[16] = seq;
            b[48] = seq;
            let mut mac = Hmac::<Sha256>::new_from_slice(&[0; 32]).unwrap();
            mac.update(&b[..80]);
            b[80..].copy_from_slice(&mac.finalize().into_bytes()[..16]);
            tx.send(&b).unwrap();
            if seq == 1 {
                blocked.recv_timeout(limit).unwrap();
            }
        }
        progress.recv_timeout(limit).unwrap();
        release.send(()).unwrap();
        reader.join().unwrap();
        output.join().unwrap();
    });
    println!("PASS deadline, stop, replay, blocked writer and UDP replacement")
}

fn check_holds(mut p: Packet) {
    use drivebench_engine::holds::Holds;
    let mut h = Holds::default();
    let a = 0x1000;
    let start = h.observe(&p, p.sent, 0, true).unwrap();
    assert_eq!(start.begins, a);
    p.seq += 1;
    assert_eq!(
        h.observe(&p, p.sent + 1000, 1000, true).unwrap().until,
        start.until
    );
    assert_eq!(h.expire(start.until), a);
    p.seq += 1;
    p.sent += 51000;
    assert_eq!(h.observe(&p, p.sent, 0, true).unwrap().held, 0);
    p.digital.as_mut().unwrap().contacts[10] = 3;
    p.seq += 1;
    assert_eq!(h.observe(&p, p.sent, 0, true).unwrap().begins, a);
    p.seq += 1;
    p.digital.as_mut().unwrap().contacts[10] = 4;
    p.digital.as_mut().unwrap().held = 0;
    assert_eq!(h.observe(&p, p.sent, 0, true).unwrap().cancel, a);
    assert!(h.observe(&p, p.sent, 0, true).is_none());
}
