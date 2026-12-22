# DB-11 Windows injection experiment

The MSBuild property `DriveBenchInjection` is unset in normal builds. For a later authorized build, set it consistently across the entire Windows build graph including Core, Receiver, Transport and Host. Use separate clean output trees at the same revision with identical production compact settings. Keep each pair together.

| Value | Export | Ordinary movement |
| --- | --- | --- |
| A | A,production-spacing | Existing rate-dependent floors |
| B | B,immediate | Zero floor, including unhinted and legacy movement |

## USB comparison

1. Keep the same phone, Android build, cable, Windows PC, ViGEm driver, power settings and foreground workload. Use 500 Hz, Touch steering, Racing and a single connection. Use the same warmup and connection procedure.
2. In Help & diagnostics select Start recording. After restart connect over USB. For about 12 seconds repeat slow steering sweeps, quick reversals, held throttle and short handbrake holds/releases. Return to neutral and Stop and save. Keep the whole recording directory for each run. Repeat A, B, B, A. Match armed time and change counts.
3. Run `python tools/latency/injection.py RECEIVER.csv HOST.csv` once per pair. Use the compact files with matching pipe identity. Add `--sequence 57131` for a specific Host sequence in a new capture. Use `--android PHONE.csv` only with a matching detailed v1 phone trace. Both PC exports include policy, process CPU and coverage. CPU spans recording initialization through export start, including idle and setup work.
4. Reject partial exports, unmatched pairs and truncated windows. The original recorder reserved 65,536 records per process, roughly 3–4 Host records per fresh input plus interruptions, probes and button activity. The precision milestone reserves 131,072 plus a separate exception lane. See DB11-PRECISION.md. Shorten both runs if necessary. Graceful exit is required. A Host replacement or multiple connections calls for a clean repeat and separate investigation of the failure.
5. Compare verified changes, median/P95/P99/max and fresh gaps over 5/10/20 ms per observed gap. Check wait opportunities in A, burst spacing in B, CPU, coalescing, IPC and backend tails, verification and safety counts. Check stage coverage in the compact CSV for missing or reordered sequences. Verification kind 5 means match, 6 mismatch, 0–4 unavailable or unverified. A small or unequal sample or no A waits is inconclusive. Check other rates separately before generalizing.

## Interpretation

The unit is a change in the quantized steering/brake/throttle tuple between consecutive accepted armed packets of one session and epoch. A repeated tuple retains the original timestamps even when its initial packet was replaced. The bridge maps session and network sequence to pipe and controller sequence. The first linked fresh completion must match XInput and differ from the preceding verified analog output. An unavailable or failed first observation is never retried as a later success. Buttons are checked in the full XInput match but button-only changes are outside this analog metric. Unbridged inputs and reads without completion include replacement, withdrawal and capture boundaries. They are not proof of packet loss.

Windows timestamps use the same monotonic clock in microseconds. HostMovementWait A/B/C are wait start, deadline and observed return. Only timer/timeout returns contribute overshoot. The sequence identifies work pending when waiting began, possibly superseded. HostCompleted A/B/C/D are submission start, post-submit timestamp, post-observation completion and selection. HostSubmit B is observation start. Brackets include possible descheduling. A gap spans fresh armed completions. Never sum independent maxima or infer why Windows delayed a thread.

Phone rows reconstruct the packet stamp, snapshot creation, touch/steering source and sensor time from authenticated fields. Touch source spans the conservative event timestamp through snapshot creation. Equal timestamps can indicate fallback and are omitted. Gyro attribution uses steering changes only. Clock bounds include offset uncertainty and drift. These are source-age estimates. Multiple callbacks can coalesce before publication. The optional detailed Android trace supplies publication and socket call timestamps for the matching sequence and snapshot. Standard compact Android does not record every send. Lost sends, the first physical contact, motor response, game polling and display latency cannot be resolved from these traces.
