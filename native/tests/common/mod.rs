use drivebench_engine::receiver::{Event, Receiver};
use hmac::{Hmac, Mac};
use sha2::Sha256;
pub const T: i64 = 1000000;
pub fn packet(seq: u64, epoch: u32, flags: u8, time: i64, contact: u8) -> [u8; 180] {
    let mut b = [0; 180];
    b[..6].copy_from_slice(b"DRC1\x05\x01");
    b[6] = flags;
    b[8] = 7;
    b[16..24].copy_from_slice(&seq.to_le_bytes());
    for i in [24, 32] {
        b[i..i + 8].copy_from_slice(&time.to_le_bytes())
    }
    b[40..44].copy_from_slice(&epoch.to_le_bytes());
    if flags & 1 != 0 {
        b[44..48].copy_from_slice(&500u32.to_le_bytes());
        b[48..50].copy_from_slice(&1234i16.to_le_bytes());
        b[58..60].fill(255)
    }
    b[80..108].fill(255);
    b[148] = contact;
    if contact & 1 != 0 {
        b[73] = 16
    }
    sign(&mut b);
    b
}
pub fn sign(b: &mut [u8]) {
    let n = b.len() - 16;
    let mut mac = Hmac::<Sha256>::new_from_slice(&[1; 32]).unwrap();
    mac.update(&b[..n]);
    b[n..].copy_from_slice(&mac.finalize().into_bytes()[..16])
}
pub fn ready() -> Receiver {
    let mut r = Receiver::new(7, &[1; 32], 4, true);
    for i in 0..8 {
        let a = T - 10000 + i * 1000;
        assert!(r.sync(a, a, a, a + 200))
    }
    r.completed(T, T);
    assert!(!r.arm(T, false, true));
    assert_eq!(r.ingest(&packet(1, 1, 66, T, 0), T, true), Event::Proof);
    assert!(!r.arm(T, false, false));
    assert!(r.arm(T, false, true));
    r
}
