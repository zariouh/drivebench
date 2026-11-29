# Receiver 0.3.2 — verification

**Date:** 1 November 2026, Africa/Casablanca. **Phone:** installed Android Preview 0.3.3, unchanged. **Observed physical symptom:** screenshot 1000051223.png / libfile_a5edc87962e08191bb445ec4daf2f284 reports Input source deadline expired; UDP 99ms, valid 99ms, drop None, while Touch mode stays paired.

## Controlled reproduction

A test-only internal callback suspends feedback immediately before a send. The public production constructor passes null, so there is no injected delay in the delivered app. The regression runs a pinned TLS session and actual authenticated UDP loopback, with continuous input carrying valid 25 ms-old source snapshots. It holds feedback for 90 ms. Because the source budget is 100 ms, blocking receipt for that interval causes source expiry in the original inline-feedback architecture.

The old path, with only the test hook added, **fails**: continuous input remains armed while outgoing feedback is stalled. The failed baseline and its source snapshot are under verification/wifi-0.3.2. After separating feedback sending, the same scenario **passes** and the received sequence continues to advance during the stall. A further test closes a peer while feedback is blocked and verifies another session obtains feedback unarmed without releasing the old peer's gate.

This is a reproduced software defect consistent with the class of symptom. It is not proof that a feedback send stalled on the real PC or that other gap sources are absent. The fake test phone does not simulate Android's feedback watchdog; that is unchanged in the delivered phone. The controlled stall test isolates the receiver's receive/return-channel coupling.

## Implementation

A System.Threading.Channels capacity-one channel uses DropOldest, one producer and one consumer, with synchronous continuations disabled. The receive loop uses nonblocking TryWrite; a separate task awaits network transmission. The worker coalesces waiting feedback after delay, paces sends at nominal 20 Hz, stamps/signs just before send and rechecks session identity. Cancellation is per session; old-peer send errors cannot disarm a replacement peer. The queue holds at most one waiting record plus one in-flight item. All keys remain owned by the current session and are not copied into the queue.

Android, Core and output-Host implementation files are byte-identical to the prior checkpoint. Host packages.lock.json only adds an empty win-x64 target graph during restore; the managed ViGEm client pin stays 1.21.256. No numerical freshness limit, lease, driver code, control mapping, trust, epoch or re-arm rule changed. The new PC package reuses the same phone and driver.

## Actual checks

| Check | Result |
| --- | --- |
| Old architecture + new stalled-feedback test | Expected FAIL reproduced before the fix; final failure is captured in before-feedback-fix.log |
| Updated transport/network build | PASS; zero warnings/errors |
| Final standalone network suite | PASS: 41 checks; all existing 37 plus 4 feedback isolation/silence/cancellation checks |
| Incoming packet handling during stalled feedback | PASS: remains armed, throttle forwarded, fresh sequence count increases |
| Real silence and new-peer behavior | PASS: real silence still clears output; canceled blocked peer cannot hold up a new session; new session stays unarmed |
| Other TLS/UDP/bridge regressions | PASS: pin/HMAC/wire, clock, replay, old epoch, source deadline, one-shot bridge forwarding, second peer, EOF, reconnect and consumed token |
| Core checks | PASS: 21; original freshness/reorder/expiry-before-accept behavior |
| Receiver + existing Host self-contained publish | PASS: Windows x64, .NET runtime 10.0.14; Receiver 0.3.2, unchanged output Host 0.1.0 |
| Package assembly validation | Published Transport DLL equals the Transport DLL used by the completed test suite; both launchers are PE x64; required Channels runtime DLL is present |
| ViGEm client / WPF shared runtime | Managed client DLL equals original working package; preserve WPF WindowsBase.dll rather than console facade |
| ZIP CRC and per-file SHA-256 | Validated after packaging; see package-validation.json |
| Real Windows named pipes and virtual device for 0.3.2 | NOT OBSERVED; prior Linux separate-process named-pipe check was blocked by SocketException 13, not rerun for this unchanged Host/Core implementation |
| User's recurring pause resolved | NOT YET CONFIRMED |

The first full log collected alongside a publish ended without the final suite summary; a standalone rerun completed with 41 checks. After send-time timestamp/rate/session refinements, the final standalone suite completed again. The final published Transport assembly is byte-identical to that tested assembly. No Windows or Android physical latency, battery or driver-qualification result is invented.

Evidence directory **verification/wifi-0.3.2** contains the expected failing before log/source, completed after log/build, publish logs, core results and user evidence transcription. Pinned SDK 10.0.403, QRCoder 1.8.1, Nefarius.ViGEm.Client 1.21.256. No new external dependency is required: Channels is included in the .NET shared framework. Source reference: https://learn.microsoft.com/en-us/dotnet/core/extensions/channels .

Android low-latency Wi-Fi mode was researched as another possible mitigation but was not added in this PC-only update. This screenshot does not isolate phone power-save behavior, and adding a new APK/permissions at the same time would mix changes unnecessarily. If real gaps remain after the reproduced receiver bug is corrected, investigate sender/Wi-Fi/PC scheduling with fresh evidence rather than assume the radio is at fault.
