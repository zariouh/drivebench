mod common;
use common::*;
use stats_alloc::{Region, StatsAlloc, INSTRUMENTED_SYSTEM};
use std::alloc::System;
#[global_allocator]
static GLOBAL: &StatsAlloc<System> = &INSTRUMENTED_SYSTEM;
#[test]
fn ordinary_path() {
    let mut r = ready();
    let mut buf = [0; 176];
    let mut frames = Vec::new();
    for i in 0..1000 {
        frames.push(packet(2 + i, 2, 67, T + i as i64 * 100, 1))
    }
    use drivebench_engine::{
        host::{History, Writer},
        ingress::{Echo, Replies, Ring},
        ipc::Mailbox,
    };
    let ring = Ring::new().unwrap();
    let replies = Replies::new().unwrap();
    let mailbox = Mailbox::new().unwrap();
    let mut history = History::default();
    let mut writer = Writer::new(std::io::sink());
    let mut controller = drivebench_engine::controller::Controller::default();
    let neutral = drivebench_engine::ipc::encode(
        &mut buf,
        &drivebench_engine::receiver::Event::Neutral,
        1,
        1,
        T,
        10000000,
    )
    .unwrap();
    assert!(controller.accept(neutral, T, 10000000).unwrap());
    controller.select(T).unwrap();
    let trace = drivebench_engine::capture::Capture::new(1);
    let start = std::time::Instant::now();
    let region = Region::new(GLOBAL);
    for (i, b) in frames.iter().enumerate() {
        let now = T + i as i64 * 100;
        ring.push(b, now).unwrap();
        let d = ring.next().unwrap().unwrap();
        let action = r.ingest(&d.data[..d.len], now, true);
        trace.packet(&action, true, b, [now; 5]);
        trace.bridge(1, i as u64 + 2, &action, now, now);
        if i == 0 {
            writer
                .send(&drivebench_engine::receiver::Event::Neutral, now, 10000000)
                .unwrap();
        }
        writer
            .tracked(&action, now, 10000000, |seq, epoch| {
                history.register(seq, epoch, &action)
            })
            .unwrap();
        replies
            .offer(Echo {
                seq: i as u64,
                sent: now,
                epoch: 2,
                received: now,
                admitted: now,
                neutral: false,
            })
            .unwrap();
        if i % 250 == 0 {
            assert_eq!(replies.next(&|| now).unwrap().unwrap().seq, i as u64);
        }

        let encoded =
            drivebench_engine::ipc::encode(&mut buf, &action, i as u64 + 2, 1, now, 10000000)
                .unwrap();
        assert!(controller.accept(encoded, now, 10000000).unwrap());
        let report = controller.select(now).unwrap();
        assert_eq!(report.seq, i as u64 + 2);
        trace.output(
            1,
            &drivebench_engine::host::Completed {
                time: now,
                seq: report.seq,
                epoch: report.epoch,
                state: report.state,
                real: false,
                matched: true,
                buttons: report.buttons,
                axes: report.axes,
            },
            [now, now, now, now, now, now, i as i64 + 1, now, 4],
        );
        std::hint::black_box(report);
        mailbox.publish(action).unwrap();
    }
    std::hint::black_box(&history);
    let stats = region.change();
    println!(
        "1000 ring + V5 admissions + mailbox + IPC + Host admission/selection + history + feedback queue {:?} {:?}",
        start.elapsed(),
        stats
    );
    assert_eq!(stats.allocations + stats.reallocations, 0)
}
