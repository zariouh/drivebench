// DriveBench.Core HostStatusMailbox v2. Only a stable copy may renew progress.
use crate::host::Completed;
use std::io;
#[derive(Debug, PartialEq, Eq)]
pub enum Verification {
    Unknown,
    DryRun,
    Pending,
    InvalidIndex,
    Unavailable,
    Match,
    Mismatch,
}
#[derive(Debug)]
pub struct Snapshot {
    pub report: Completed,
    pub verification: Verification,
    pub player: Option<u8>,
    pub error: i32,
    pub since: i64,
    pub duration: i64,
    pub observed: Option<[u8; 16]>,
}
impl Snapshot {
    pub fn decode(data: &[u8; 80], freq: i64) -> io::Result<Self> {
        let report = Completed::read(&mut &data[..40], freq)?;
        let v = &data[40..];
        let observed: [u8; 16] = v[16..32].try_into().unwrap();
        let kind = match v[0] {
            1 => Verification::DryRun,
            2 => Verification::Pending,
            3 => Verification::InvalidIndex,
            4 => Verification::Unavailable,
            5 => Verification::Match,
            6 => Verification::Mismatch,
            _ => Verification::Unknown,
        };
        let has_read = matches!(kind, Verification::Match | Verification::Mismatch);
        let matches = observed[..2] == report.buttons.to_le_bytes()
            && observed[2..4] == report.axes[2..4]
            && observed[4..6] == report.axes[..2]
            && observed[6..12] == [0; 6];
        if v[1] > 4
            || report.matched != (kind == Verification::Match)
            || report.real == (kind == Verification::DryRun)
            || (has_read && (v[1] == 0 || matches != report.matched))
        {
            return Err(io::ErrorKind::InvalidData.into());
        }
        Ok(Self {
            report,
            verification: kind,
            player: v[1].checked_sub(1),
            error: i32::from_le_bytes(v[4..8].try_into().unwrap()),
            since: i64::from_le_bytes(v[8..16].try_into().unwrap()),
            duration: i64::from_le_bytes(v[32..40].try_into().unwrap()),
            observed: has_read.then_some(observed),
        })
    }
}
// Bounded seqlock read. Neither a torn copy nor an unavailable view signals progress.
pub fn read(mut word: impl FnMut(usize) -> u32, freq: i64) -> io::Result<Option<Snapshot>> {
    use std::sync::atomic::{fence, Ordering};
    for _ in 0..3 {
        let before = word(0);
        if before == 0 || before & 1 != 0 {
            continue;
        }
        fence(Ordering::SeqCst);
        let mut b = [0; 80];
        for (i, out) in b.chunks_exact_mut(4).enumerate() {
            out.copy_from_slice(&word(i + 2).to_le_bytes());
        }
        fence(Ordering::SeqCst);
        if before == word(0) {
            return Snapshot::decode(&b, freq).map(Some);
        }
    }
    Ok(None)
}
