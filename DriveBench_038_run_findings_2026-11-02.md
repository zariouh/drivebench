# DriveBench 0.3.6 / Receiver 0.3.8: remaining pauses

2 November 2026. Evidence study and proposed correction; production applications and the 100 ms active source/output cutoff have not been changed.

The latest run still fails the user's goal of driving without recurrent manual Resume. Increasing the active cutoff is a legitimate product tradeoff, but it cannot by itself correct the two independent recovery-policy mechanisms verified below. Recommend correcting these first and targeting the periodic Wi-Fi disturbance through supported Windows APIs. Do not simply raise the neutral recovery budget again.

## Evidence from this run

Inputs: uploaded `DriveBench-receiver-timing(3).log` (Library identity `libfile_c910399bebd48191adca5c801f5a2962`) and the user's pasted Android 0.3.6 report naming Receiver 0.3.8. Local copies, reproducible analysis, CSV, episode JSON and policy witnesses are under `verification/receiver-0.3.8/followup-2026-11-02/`.

The PC recorded 16 suspensions and **13 completed fresh-input recoveries**, followed by four network-policy manual latches. Android observed seven recoveries. These are different observation layers: the PC records individual admission grants, while Android records the state transitions it observes in acknowledgements. Some grants in the PC log are only 35–50 ms apart. A missed intermediate state is plausible; the counter difference is not proof of lost or fabricated recovery.

| First recorded PC recovery transition (UTC) | Spacing from previous start | Fresh recoveries in cluster | Time to manual latch | Socket age at latch |
| --- | ---: | ---: | ---: | ---: |
| 14:19:22.232 | — | 5 | 1,100.487 ms | 67.656 ms |
| 14:20:22.307 | 60.074893 s | 2 | 1,009.772 ms | 160.989 ms |
| 14:21:22.218 | 59.911189 s | 4 | 1,009.218 ms | 167.832 ms |
| 14:22:22.128 | 59.909721 s | 2 | 1,009.722 ms | 174.706 ms |

Spacing/duration calculations use the PC monotonic microsecond fields. Wall-clock labels identify the records. The first logged transition can follow the actual challenge slightly; this table does not claim exact outage start times or durations of every neutral interval.

There is also a separate phone focus-loss pause, matched by the earlier PC Stop record. It must remain a deliberate hard stop. The latest `WINDOW_FOCUS` summary describes the report-time state; the frozen network-fault snapshots show `disabled=NONE`, fresh input-owner ages of 3–8 ms and approximately 17 ms sender wakes. Do not blame those four network latches on focus loss.

Receiver lifetime maxima: queue 28.115 ms, work 8.008 ms, gate 0.806 ms; overflow zero. Worker threads were alive at the fault snapshots; False/False in the final header follows shutdown. These measurements do not show a 150–500 ms downstream admission stall. They do not measure all time before the socket-read timestamp, nor prove a radio-only cause. GC counts do not identify a pause cause. No matched NIC capture was supplied for this run.

## Two verified policy mechanisms

1. **Reverse feedback loss can itself interrupt otherwise fresh forward input.** `SenderHealth.interruption` returns `FEEDBACK_DELAY` at more than 150 ms since return feedback. `SessionCoordinator.plan` turns that into an authenticated Suspend while DRIVING. The PC immediately enters neutral recovery on Suspend, independent of the remaining active source lease. Thus a larger 100 ms output cutoff does not prevent this separate interruption trigger. This mechanism is verified in code; the logs alone do not establish that forward input stayed fresh during every particular feedback gap.

2. **The recovery budget is anchored to the first interruption across multiple genuine recoveries.** `Admission.SuspendInput` starts a one-second episode. An authenticated, fresh post-challenge candidate with Host readiness re-arms output, but only 500 ms of uninterrupted health clears the original episode. Repeated actual grants can therefore still end in a manual latch around that episode's one-second boundary. This is what the logged declining recovery budgets show. Increasing 300 ms to 1,000 ms helped individual gaps but did not fix this clustered behavior.

The deterministic `PolicyWitness` project references the unchanged delivered Transport source, signs/decodes its packets, and supplies a valid clock and Host-readiness witness. It passed:

- Authenticated Suspend starts neutral recovery with **94.995 ms** still remaining on a valid active source lease.
- Five genuinely fresh post-challenge grants at +50, +270, +310, +810 and +940 ms do not renew the original episode. A new interruption at +1,100 ms hard-latches despite **94.440 ms** remaining on the current fresh source lease.

These are unit-level mechanism witnesses, not a packet-for-packet replay or a native driver qualification. Build: .NET 10.0.403, zero warnings/errors. Existing production files were compared with the delivered checkpoint; restore-generated Core/Transport lockfile differences were restored. No production source changes or new app builds are included in this study.

## Recommended implementation

### A. Give forward-input freshness and return-feedback health separate responsibilities

- While the actual foreground input owner and required sensor remain fresh, delayed return telemetry should display degraded link health without itself sending Suspend or suppressing genuinely new authenticated full-state input.
- The PC remains authoritative for the unchanged 100 ms source/output deadline. Real forward-source silence or stale input still neutralizes output. Stop, focus/background, gesture cancellation, driver failure, invalid clock confidence and session failures retain their explicit behavior.
- Initial arming and recovery still need valid authenticated PC state and Host neutral acknowledgement. A blocked return path cannot invent a challenge, create neutral proof or auto-arm an unconfirmed state.
- Test a 500 ms return-only feedback interruption with healthy forward input; test the opposite direction separately. Confirm return-only health loss no longer manufactures a source suspension, and genuine forward expiry still neutralizes within the original bound.

### B. Base recovery eligibility on genuine progress, not the first glitch forever

- A successful authenticated admission of genuinely new post-challenge source input, with the required Host acknowledgement, is real progress. Let that completed recovery end the old episode and establish eligibility for a subsequent interruption.
- Keep a bounded timeout for a **continuous failure to regain usable source input**. Do not stretch an old one-second budget across multiple completed genuine recoveries. The 500 ms stability interval can remain a quality/hysteresis diagnostic rather than forcing Resume after real progress.
- Never renew eligibility from a heartbeat, status/neutral packet, duplicate sequence, cached input snapshot, old timestamp, unqualified epoch change or delayed acknowledgement. Android and PC must agree about completed progress even if Android misses a short intermediate DRIVING acknowledgement; use authenticated progress evidence, not just a new challenge epoch.
- Preserve Stop precedence, source-age limits, full-state semantics, sequence/session/authentication checks, conservative clock bounds and fresh post-challenge production. Test repeated clusters, stale replay, sensor/UI stalls, blocked return state, Stop during recovery and long genuine absence of usable input.

These are proposed behavioral corrections; they have not yet been shipped. The prior user approved genuine fresh-input recovery, but these details must be reviewed in the implementation rather than reduced to another timeout increment.

### C. Target the periodic disturbance with Windows' supported Wi-Fi latency controls

The near-60-second timing is a strong lead for periodic scan/off-channel work. Microsoft documents periodic WLAN scans around 60 seconds in some configurations and warns that scanning can increase latency. This consistency is **not proof** that a scan caused this run.

Use a session-scoped Native Wi-Fi `media_streaming_mode` request on the correctly identified WLAN interface where supported. Consider background-scan inhibition as a separately measured fallback only where connected-state requirements permit. Record API result, queried effective state and bounded scan/roam notifications. Restore/release the app's requests on disconnect/close and test failure cleanup; do not assert crash restoration without validating the native client semantics.

The current 192.168.137.1 path is Windows Mobile Hotspot/Wi-Fi Direct. Resolve its physical radio relationship explicitly. These opcodes require a connected WLAN interface, so hotspot-only adapter roles may reject them. Report unsupported status honestly; do not apply changes to an unrelated adapter. Media-streaming priority still allows forced scans and other disruptive work, so no guaranteed cure is implied.

No fake traffic, permanent registry changes, global WLAN AutoConfig shutdown, Ethernet requirement, driver replacement or separate generic capture utility. The Android low-latency lock is already held; acquiring another copy would not be a new fix.

## If we later change the active cutoff

| Active source/output cutoff | Additional maximum held-command time versus 100 ms |
| --- | ---: |
| 100 ms | 0 ms |
| 200 ms | 100 ms |
| 250 ms | 150 ms |

This is a maximum source-age policy, not extra delay added to each healthy input packet. A delivered intentional Stop still acts immediately. A larger cutoff allows the last steering/throttle command to persist longer when fresh source input disappears; it does not predict a new finger position, remove PacketAge rejection, or solve feedback-triggered suspension and fixed recovery-episode expiry by itself.

If brief neutral dips remain after A–C, an explicitly selected 200–250 ms mode is reasonable to evaluate for this game controller. It must be coordinated across Receiver, Host/Core lease policy and capability negotiation, preserving real source timestamps and stop rules. Changing a single receiver constant is insufficient. The user is currently considering the tradeoff; no new cutoff has been approved or implemented in this record.

## Primary sources checked 2 November 2026

- Microsoft, WlanScan: https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlanscan — periodic scans and latency caveat.
- Microsoft, WLAN_INTF_OPCODE: https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/ne-wlanapi-wlan_intf_opcode — streaming/background-scan controls and connected-state requirements.
- Microsoft, WlanSetInterface: https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlansetinterface — supported setter API.
- Microsoft, WDI task priority: https://learn.microsoft.com/en-us/windows-hardware/drivers/network/wdi-task-command-priority-and-existing-state — media-streaming priority skips non-forced scans but still permits interruption by forced scans.

Success must be checked during an ordinary Wi-Fi game run across several observed minute boundaries: manual latches, actual neutral duration, source freshness and effective native request state. A passing unit test or accepted API request is not evidence that the physical interruption has disappeared.
