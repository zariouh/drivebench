use drivebench_engine::status::{read, Verification};
fn fixture() -> [u8; 88] {
    let mut b = [0; 88];
    b[0] = 2;
    b[8..12].copy_from_slice(b"DBS1");
    b[12..15].copy_from_slice(&[1, 1, 1]);
    b[16..24].copy_from_slice(&1000i64.to_le_bytes());
    b[36] = 21;
    b[48] = 5;
    b[49] = 1;
    b[68] = 21;
    b
}
fn word(b: &[u8; 88], i: usize) -> u32 {
    u32::from_le_bytes(b[i * 4..i * 4 + 4].try_into().unwrap())
}
#[test]
fn status_seqlock() {
    let mut b = fixture();
    for rev in [0, 1, 3] {
        b[0] = rev;
        assert!(read(|i| word(&b, i), 1_000_000).unwrap().is_none())
    }
    let mut calls = 0;
    assert!(read(
        |i| if i == 0 {
            calls += 2;
            calls
        } else {
            word(&b, i)
        },
        1_000_000
    )
    .unwrap()
    .is_none());
    assert_eq!(calls, 12);
    let mut torn = true;
    let x = read(
        |i| {
            if i == 0 && torn {
                torn = false;
                1
            } else if i == 0 {
                4
            } else {
                word(&b, i)
            }
        },
        1_000_000,
    )
    .unwrap()
    .unwrap();
    assert_eq!(x.verification, Verification::Match);
    assert_eq!(x.report.time, 1000);
    assert_eq!(x.player, Some(0));
}
#[test]
fn verification_is_not_a_heartbeat() {
    let mut b = fixture();
    b[68] = 22;
    assert!(read(|i| word(&b, i), 1_000_000).is_err());
    b[14] = 0;
    for (code, kind) in [
        (6, Verification::Mismatch),
        (4, Verification::Unavailable),
        (2, Verification::Pending),
    ] {
        b[48] = code;
        let x = read(|i| word(&b, i), 1_000_000).unwrap().unwrap();
        assert_eq!(x.verification, kind);
        assert!(!x.report.matched);
    }
    b[36..38].copy_from_slice(&i16::MIN.to_le_bytes());
    assert!(read(|i| word(&b, i), 1_000_000).is_err());
}
