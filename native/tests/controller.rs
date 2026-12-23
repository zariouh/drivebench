mod common;
use common::*;
use drivebench_engine::{controller::Controller, ipc, receiver::Event};
const F: i64 = 1_000_000;
fn submit(c: &mut Controller, e: &Event, seq: u64, epoch: u32, now: i64) -> bool {
    let mut buf = [0; 176];
    let msg = ipc::encode(&mut buf, e, seq, epoch, now, F).unwrap();
    c.accept(msg, now, F).unwrap()
}
fn setup() -> (Controller, Event) {
    let mut c = Controller::default();
    assert!(submit(&mut c, &Event::Neutral, 1, 1, T));
    let movement = ready().ingest(&packet(2, 2, 67, T, 1), T, true);
    (c, movement)
}
#[test]
fn latest_after_barrier_and_replay() {
    let (mut c, e) = setup();
    assert!(submit(&mut c, &e, 2, 1, T));
    assert!(submit(&mut c, &e, 3, 1, T));
    assert!(!submit(&mut c, &e, 2, 1, T));
    assert_eq!(c.select(T).unwrap().state, 0);
    let report = c.select(T).unwrap();
    assert_eq!((report.seq, report.buttons), (3, 4096));
    assert_eq!(report.axes, [210, 4, 0, 255]);
    assert!(submit(&mut c, &Event::Neutral, 4, 2, T));
    assert!(!submit(&mut c, &e, 5, 1, T));
    let idle = c.select(T).unwrap();
    assert_eq!((idle.state, idle.axes, idle.buttons), (0, [0; 4], 0));
}
#[test]
fn expiry_precedes_renewal_and_requires_new_epoch() {
    let (mut c, mut e) = setup();
    c.select(T).unwrap();
    if let Event::Move { deadline, .. } = &mut e {
        *deadline = T + 1000;
    }
    assert!(submit(&mut c, &e, 2, 1, T));
    c.select(T).unwrap();
    if let Event::Move { deadline, .. } = &mut e {
        *deadline = T + 100000;
    }
    assert!(!submit(&mut c, &e, 3, 1, T + 1000));
    assert_eq!(c.select(T + 1000).unwrap().state, 2);
    assert!(!submit(&mut c, &Event::Neutral, 4, 1, T + 1001));
    assert!(submit(&mut c, &Event::Neutral, 5, 2, T + 1001));
    assert!(submit(&mut c, &e, 6, 2, T + 1001));
    assert_eq!(c.select(T + 1001).unwrap().state, 0);
    assert_eq!(c.select(T + 1001).unwrap().seq, 6);
}
#[test]
fn no_hold_resurrection_and_release_before_repress() {
    let (mut c, mut e) = setup();
    c.select(T).unwrap();
    if let Event::Move { buttons, .. } = &mut e {
        buttons.until = T + 1000
    }
    assert!(submit(&mut c, &e, 2, 1, T));
    assert_eq!(c.select(T).unwrap().buttons, 4096);
    if let Event::Move { buttons, .. } = &mut e {
        buttons.until = T + 3000;
        buttons.cancel = 0;
        buttons.begins = 0
    }
    assert!(submit(&mut c, &e, 3, 1, T + 1000));
    assert_eq!(c.select(T + 1000).unwrap().buttons, 0);
    if let Event::Move { buttons, .. } = &mut e {
        buttons.begins = 4096
    }
    assert!(submit(&mut c, &e, 4, 1, T + 1001));
    assert_eq!(c.select(T + 1001).unwrap().buttons, 4096);
    if let Event::Move { buttons, .. } = &mut e {
        buttons.cancel = 4096
    }
    assert!(submit(&mut c, &e, 5, 1, T + 1002));
    assert_eq!(c.select(T + 1002).unwrap().buttons, 0);
    assert_eq!(c.select(T + 1002).unwrap().buttons, 4096);
    assert_eq!(c.select(T + 3000).unwrap().buttons, 0);
}
#[test]
fn menu_is_bounded_and_never_arms() {
    let (mut c, _) = setup();
    c.select(T).unwrap();
    let menu = Event::IdleMenu {
        until: T + 40000,
        proof: false,
    };
    assert!(submit(&mut c, &menu, 2, 1, T));
    let report = c.select(T + 2000).unwrap();
    assert_eq!((report.state, report.buttons, report.seq), (0, 16, 0));
    assert_eq!(c.select(T + 72000).unwrap().buttons, 0);
    assert!(submit(&mut c, &menu, 3, 1, T + 72000));
    assert!(c.select(T + 72000).is_err());
}
#[test]
fn exhaustion_and_malformed_ipc() {
    let (mut c, e) = setup();
    let mut buf = [0; 176];
    let msg = ipc::encode(&mut buf, &e, u64::MAX, 1, T, F).unwrap();
    assert!(c.accept(msg, T, F).unwrap());
    assert!(!submit(&mut c, &e, 2, 1, T));
    buf[8..16].fill(0);
    assert!(c.accept(&buf, T, F).is_err());
    for n in 0..176 {
        assert!(c.accept(&buf[..n], T, F).is_err())
    }
    let (mut c, _) = setup();
    buf[8] = 2;
    buf[56] = 3;
    assert!(c.accept(&buf, T, F).is_err());
}

#[test]
fn armed_analog_barrier_preserves_independent_hold() {
    let (mut c, _) = setup();
    let mut r = ready();
    c.select(T).unwrap();
    let press = r.ingest(&packet(2, 2, 67, T, 1), T, true);
    assert!(submit(&mut c, &press, 2, 1, T));
    assert_eq!(c.select(T).unwrap().buttons, 4096);
    let mut center = packet(3, 2, 67, T + 1, 1);
    center[48..60].fill(0);
    sign(&mut center);
    let centered = r.ingest(&center, T + 1, true);
    let movement = r.ingest(&packet(4, 2, 67, T + 2, 1), T + 2, true);
    assert!(submit(&mut c, &centered, 3, 1, T + 1));
    assert!(submit(&mut c, &movement, 4, 1, T + 2));
    let barrier = c.select(T + 2).unwrap();
    assert_eq!(
        (barrier.seq, barrier.axes, barrier.buttons),
        (3, [0; 4], 4096)
    );
    assert_eq!(c.select(T + 2).unwrap().seq, 4);
}

#[test]
fn cold_start_still_requires_a_fresh_neutral_barrier() {
    let mut c = Controller::default();
    let mut buf = [0; 176];
    let old = ipc::encode(&mut buf, &Event::Neutral, 1, 1, T, F).unwrap();
    let boot = T + 400_000;
    assert!(!c.accept(old, boot, F).unwrap());
    let first = c.select(boot).unwrap();
    assert_eq!((first.epoch, first.state, first.seq), (0, 0, 0));
    assert!(submit(&mut c, &Event::Neutral, 2, 1, boot));
    let fresh = c.select(boot).unwrap();
    assert_eq!((fresh.epoch, fresh.state, fresh.buttons), (1, 0, 0));
}
