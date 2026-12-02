# Diagnostic flight recorder

Receiver feedback generation is input-triggered at the existing 50 ms minimum interval. Its one-item DropOldest channel and the sender's explicit latest-item drain are separate coalescing points. A socket return means locally submitted. A matching authenticated sequence means observed by the Android app. An unmatched sequence is not proof of radio loss.

Android's current proof is tied to the original registered send-plan time and eligible echo in the current epoch. The TCP ACK carries release/arm state. It cannot refresh the UDP proof. A diagnostic sample must never take a new sender lock or renew a lease.

Use typed bounded in-memory events, a separate bounded incident ring and fixed-size on-disk checkpoints. Hot paths record primitive values and do not format text or write files. The Receiver freezes the Host's shared progress and recent output-worker timeline before terminating it. The export includes the current and previously retained evidence without exposing raw application logs or authentication data.

## Builds and design

The recorder is supplemented by [opt-in application timing and packet capture](../tools/latency/README.md) for full-session correlation. Use the complete matched Windows folder for Host history. Matched Receiver 0.3.32 and Host 0.3.25 use a versioned shared completed-status snapshot that includes XInput observations. The original 40-byte status over the pipe remains available to older peers. An older Host’s false match bit alone only establishes that verification was unavailable or unsuccessful.

`hosts.json` includes the latest submitted report and up to 32 observation transitions per Host instance. Each can contain the observation category, player slot if assigned, native error or interop HRESULT, report comparison after a successful read, and the check runtime and category start in local QPC ticks. Subtract category start from completion timestamp to get elapsed disagreement, using the manifest's QPC frequency. The Host identity and PID anchor those observations. Readback is observational and currently runs synchronously after each submission. The existing watchdog still covers blocked submission or verification. The manifest identifies the build, source revision when present, and recorder configuration. Historical ZIPs may lack these optional fields.

- Android and Receiver each retain 32,768 normal events and 256 rate-limited incident examples. The hot writer reserves an order, attempts a slot once, copies primitives, then publishes the committed order. The reader validates the order on both sides of its copy. No producer waits for export or a reader. Retained context varies with input and feedback rate. At approximately 200–400 events/s the main ring covers 82–164 seconds. Incident counts and first/latest observed times cover the current process lifetime. Ring overwrite, contended claims and missing snapshot rows are separate counters.
- Android's primitive arrays use about 3.5 MiB for the main ring. The Windows Receiver's fixed slots use about 3.3 MiB. The Host uses a private named map of about 320 KiB per supervised instance, including a 4,096-row worker lane, a 1,024-row pipe-reader lane and latest point markers. These lanes have separate writers and local reservation orders. The Receiver captures up to 1,024 worker rows and 512 frame rows per Host snapshot, retains four retired snapshots, and includes the current one if available. No Host disk write is needed to preserve its pre-termination evidence.
- The apps write a compact 3,072-row checkpoint about every 30 seconds, and an 8,192-row incident excerpt and follow-up at a minimum spacing of six seconds while scheduling permits. Android also requests a background checkpoint on pause. Receiver shutdown flushes its journal after output retirement. The only private checkpoint ZIP names are current, previous and incident plus fixed temporary names. Checkpoint files are atomically replaced after completion. Incident examples are suppressed until two seconds of quiet per kind/reason, while the count and observation times continue to advance. New exports include available prior-run and incident ZIPs without recursive attachment.
- Disk compression, event formatting and summaries run on background workers. There is no continuous disk stream of controller packets. File sizes are bounded by fixed row counts and fixed-width values. Nested attachment input is capped at 16 MiB each. For the implemented field limits, private checkpoint and temporary ZIPs fit within 32 MiB per app even using a conservative uncompressed estimate. Android keeps at most two shared export filenames in a dedicated cache subdirectory. Windows save destinations are user-selected and are separate from the private history limit.
- The Windows Receiver checks the shared worker markers and freezes a retained copy before killing a stalled Host. A late or partially written row is omitted. Host map readers sample live timestamps independently. The structured watchdog event contains PID, Host epoch, last applied pipe sequence, completion age, supervisor gap, and the completion-source flag. hosts.json includes the last wait reason, timeout, native thread ID, point ages and snapshot reason. A newer begin than end identifies a pending stage at that snapshot, subject to concurrent update. A missing marker is unavailable evidence.
- Windows captures display state via GUID_CONSOLE_DISPLAY_STATE and system suspend/resume via separate power broadcasts. Display values 0/1/2 mean off/on/dim. These are observations, not scheduling explanations. The absence of a notification is not evidence that a transition did not occur. [Windows power setting identifiers](https://learn.microsoft.com/en-us/windows/win32/power/power-setting-guids)

## Schema 1

Every export has manifest.json, summary.txt, events.jsonl, incidents.jsonl and timing-summary.json. Windows adds hosts.json and host-events.jsonl. Optional previous-run.zip and recent-incident.zip are separate archives with their own clock anchors. ZIPs exclude existing free-form reports, addresses, network names, certificates, secrets and payload bytes. All event arguments are typed measurements, enums or numeric identifiers. The Android provider exposes only the dedicated cache export directory and grants read access to the user-selected share target.

- **Identity and time.** The manifest gives build, component, run, PID, clock, anchor_us and anchor_utc. CI builds include a source revision. Older archives can omit it or use a historic candidate label. All duration fields use microseconds unless explicitly identified. Android uses elapsedRealtimeNanos/1000. Windows Receiver and Host use Stopwatch based on the same machine's QPC with the same boot origin. The manifest gives its frequency. Cross-process joins use instance, PID and sequences. Anchor UTC helps locate events approximately and does not synchronize devices. Reservation order is increasing inside each ring. A cross-thread sample can have an earlier time_us despite a later reservation. Same-clock elapsed time uses time_us, while cross-device joining uses identities. [Windows high-resolution timestamps](https://learn.microsoft.com/en-us/windows/win32/sysinfo/acquiring-high-resolution-time-stamps)
- **Row fields.** order, time_us, kind, reason, session, epoch, input_seq, feedback_seq, a–d and flags. Session and sequence values are decimal strings so JSON consumers retain full integer precision. Zero means unavailable where appropriate. In ordinary Receiver/Android events epoch is the network epoch or the local view of it. HOST_BRIDGE and host rows carry the Host epoch. In host rows input_seq is the pipe sequence. HOST_BRIDGE links its session and network input_seq to pipe sequence a and Host PID b. Host instance/PID accompany each exported host row. Incident examples add incident_id, scoped to the run, and severity. Compare manifest/run before interpreting rows from nested archives.

| Event | Diagnostic fields |
| --- | --- |
| Android INPUT_CAPTURE | a callback age, b touch action ordinal, flags pointer count, or GYRO for a sensor sample. No touch coordinates. |
| Android INPUT_PUBLISHED | a produced timestamp, b steering timestamp, c sensor timestamp, d arm generation. Flags bit 0 enabled, higher bits DisabledReason ordinal. |
| Android SENDER_WAKE | a previous wake gap, b snapshot produced timestamp, c steering timestamp, d sensor timestamp. input_seq is the next candidate sequence. |
| Android INPUT_PLAN / INPUT_SEND_START / INPUT_SEND_END | Plan a original sender timestamp, b snapshot timestamp, c arm generation, d recovery epoch. Send start a original timestamp, b local setup. End a local submit elapsed time, or reason for failure. Flags 1 armed, 16 Stop, 32 Suspend. |
| Android FEEDBACK_RECEIPT / FEEDBACK_VALIDATED | Match session + feedback_seq + input_seq with Receiver. Receipt a/b embed PC send/receive times, c echoed Android original timestamp. Validated a auth time, b coordinator-processing time, c local receipt gap, d number of skipped feedback sequence numbers. Neither a PC timestamp nor an Android timestamp gives a standalone one-way duration. |
| Android PROOF | input_seq is echoed sequence or expired proof's original sequence. a original sender timestamp, b proof age, c preceding receipt gap or liveness age at expiry, d plan epoch when available. Reasons ACCEPTED, UNKNOWN_ECHO, DUPLICATE, WRONG_EPOCH, INELIGIBLE and EXPIRED. Expiry observations have feedback_seq 0. |
| Android RESUME_ELIGIBILITY / RESUME_REQUEST | a proof timestamp, b proof age, c liveness age, d request ID. Reason identifies the current gate. This is separate from the cockpit sample. |
| Android RESUME_UI | a label state (1 Stop, 2 Resume, 3 Waiting), b badge ordinal, c phase ordinal, d arm generation. Flags 1 enabled, 2 visible, 4 feedback fresh, 8 proof confirmed, 16 release confirmed. |
| Android CONTROL / PAUSE / RECOVERY / SESSION | CONTROL step a before ACK, or ACK request a, phase b, arm generation c, recovery count d, flags 1 armed / 2 recovering / 4 sync / 8 ready / 16 release. PAUSE/RECOVERY a PauseCause ordinal, d request ID. SESSION START and END/CANCELLED use session ID, not pairing identifiers. |
| Receiver INPUT_ARRIVAL / INPUT_ADMISSION | Arrival time is socket-read time carried through ingress. a/b sender/sample time on the phone, c/d original source ages. A queue overflow row is unattributed to a session, with cumulative drops a and reason QUEUE. Admission a queue residence, b gate wait, c validation, d admission. Flags map the existing rejection strings. |
| Receiver FEEDBACK_DUE / FEEDBACK_ENQUEUE / FEEDBACK_OVERWRITE | Due a earliest eligibility timestamp, b late relative to it, c socket read. Enqueue a payload's existing receiver timestamp. Overwrite identifies the dropped item in the original one-item channel. |
| Receiver FEEDBACK_DEQUEUE / FEEDBACK_COALESCE / FEEDBACK_ENCODED | Dequeue a time since generation when known. Coalesce a replacement feedback sequence. Encoded a gate wait, b serialization/authentication time, c original PC wire timestamp. |
| Receiver FEEDBACK_SEND_START / FEEDBACK_SEND_END | Start a feedback eligibility time, b gap since last attempted send, c lateness after scheduled sender wait, d total generation-to-submit time. End a call duration on ACCEPTED or SocketError integer on SOCKET. A successful call means local submission. |
| Receiver CONTROL / SESSION / RECOVERY | CONTROL ACK a request ID, b local exchange duration, c recovery count, d last processed request. CONTROL failures a stage 1 TLS, 2 hello, 3 welcome, 4 tick exchange, 5 ACK write. RECOVERY a prior epoch and b deadline when present. |
| Host HOST_FRAME / HOST_ITERATION | Frame a read-to-processed duration, b original pipe frame send timestamp, flags 1 accepted and 2 armed. Iteration a gap from previous start. |
| Host HOST_WAIT_START / HOST_WAIT_RETURN | Start a WaitReason ordinal, b requested timeout, c target due time, flags 1 precise. Return a wait result (0 cancellation, 1 input, 2 precise timer, 258 timeout), b actual duration, c nonnegative lateness relative to due. |
| Host HOST_SUBMIT_START / END, HOST_READBACK_START / END, HOST_COMPLETED | Submit start a selection time, b lease deadline. End a submit duration. Readback end a readback duration, flags 1 matched. Completed a backend completion time, b gap since previous completion, flags LeaseState ordinal. |
| Receiver HOST_WATCHDOG | a PID, b completion age, c supervisor gap, flags 1 shared completion source. Match with hosts.json and host-events.jsonl. |

Receiver rejection IDs 0–15 are None, Session, Sequence, Stop, Epoch, Suspended, PhoneAge, Released, NotNeutral, RecoverySource, HostNeutral, NotArmedOrMode, PacketAge, Clock, SourceAge, Future, BeforeOutputReplacement. 255 is a new/unmapped code. Android enums are in their production sources. The diagnostic thresholds (for example 120 ms feedback gap, 35 ms sender gap, 25 ms PC stage delay) classify observations only.

## How to diagnose a gap

Join on session + feedback_seq + input_seq. Inspect PC generation eligibility, input arrival, admission, enqueue/overwrite, dequeue/coalesce, encode, send start and send return. Then inspect Android receipt, validation, proof decision, eligibility and actual presentation. If the PC did not generate feedback, check its triggering input and local timing. If it generated but superseded it, the recorded overwrite or coalesce identifies the reason. If the PC submitted two messages 50 ms apart but the Android app read them 150 ms apart, the available evidence puts the discrepancy between the local PC submit and the app read. It does not separate network delay, loss, kernel buffering and Android scheduling. The companion tools/flight/correlate.py script prints joins and local gap comparisons with only Python's standard library.

If the Host stalls, start with hosts.json and HOST_WATCHDOG. Compare the iteration, wait, gate, submit, readback and publication points. A wait seen as pending after its requested timeout could reflect a blocked OS wait or runnable thread starvation. To separate them use the PID and native output thread ID in [Windows Performance Recorder / CPU Usage (Precise)](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/cpu-analysis). For unresolved PC-submit-to-Android-read gaps, a synchronized packet capture or Android scheduling trace may be needed. A device-wide process kill, power loss or suspended checkpoint worker can lose events since the last committed checkpoint. Exports expose incomplete reads and overwritten rows.

## Physical validation

1. Extract the complete Windows 0.3.15/0.3.16 package into a new folder. Install the signed Preview 0.3.33 APK over 0.3.32. Keep the previous versions. Start Receiver on the same Wi-Fi and pair or reconnect as usual at 60 Hz.
2. Drive normally for several minutes. Stop ten times, leave three pauses for 30–60 seconds, and manually Resume when offered. If Waiting appears or flickers, note the clock time. Check PC output stays neutral until a new eligible tap. Use the real cockpit in Touch and Gyro modes. Do not test delays while actively racing.
3. While stopped, observe a naturally occurring feedback gap. If convenient, briefly disconnect/reconnect Wi-Fi from the usual Android controls and then re-pair/reconnect. This also covers lifecycle traces. In a separate stationary run note any automatic recovery. The new logs should show whether it came from forward input, returned feedback, or output.
4. Test idle with no phone, then normal Windows display-off/on and AC/battery changes. Leave the output running for at least two minutes, with repeated launches. If a watchdog restart occurs, export from the Receiver immediately after the replacement. The ZIP should contain the retired PID snapshot. Manual Restart controller while released is a safe way to exercise retirement history. A real watchdog test can be left to naturally occurring failures or the automated forced-stall test.
5. On Android choose **Connection details → Export Diagnostics**, or **Control Center → Connection report → Export Diagnostics**. Choose a local share target. It works after disconnection. On Windows click **Export Diagnostics** and save the ZIP. Send the two ZIPs together and indicate the incident clock time and scenario. Existing background/Stop behavior still applies if the Android chooser takes focus.

## Rollback

For Windows, close Receiver and its Host, then reopen the previous matched Receiver 0.3.14 / Host 0.3.15 folder. Keep the diagnostics ZIPs and source snapshots. For Android keep the [original signed 0.3.32 APK](https://chatgpt.com/library?file_id=libfile_aaaa82b94b108191902588a0138a922f&account_id=personal). Both APKs are debuggable and use the same application ID and signing certificate. With USB debugging and Android Platform Tools use `adb install -r -d .\drivebench-android-preview-0.3.32.apk` to keep app data and request downgrade from code 36 to code 35. If Android refuses, leave the app installed and use a same-signed rebuild of 0.3.32 with a version code higher than the installed version. Re-pairing may be needed because the credential is process memory only. [ADB install options](https://developer.android.com/tools/adb)
## Verification

- Android built offline with the cached JDK, Gradle and Android SDK. `testDebugUnitTest`, `lintDebug` and `assembleDebug` passed. All 244 JVM tests passed in 30 suites, with no failures, errors or skips. Lint reported 0 errors and 15 baseline warnings. Three new recorder tests cover concurrent consistent reads, overwrite accounting, repeated gaps, ZIP schema, secret exclusion, genuine expiry, duplicate/wrong-epoch rejection and explicit eligibility. The recorder tests also passed in a 64 MiB HotSpot heap.
- The self-contained Windows x64 Receiver and Host builds passed with locked dependencies. Linux tests exercised a 400,000-event concurrent ring under a 64 MiB GC heap limit, safe journal shutdown/rotation, bounded shared Host history, a real supervisor watchdog decision against a stalled fake backend, feedback overwrite/coalesce with delayed sends, and reconnect with a new session. The prior status delivery suite passed 20 authenticated reconnects with blocked status, Stop, source expiry and stalled Submit/readback cases. The lifecycle suite passed 120 TLS/UDP reconnects and 300 watchdog/epoch cases. Twelve isolated cold idle starts and authenticated 60/90/120/60 Hz rate/recovery checks passed. The canonical Linux network suite stopped after 114 checks at the existing 120–150 ms hold assertion. The assertion remains in the source.
- The example Receiver ZIP comes from the production C# loopback paths with an injected feedback sender delay and a fake stalled Host. The Android ZIP replays its authenticated feedback receipts through the production Kotlin proof coordinator and archive writer. Its UI rows are synthesized from policy, not captured from a physical Android view. The examples contain six exact session/feedback/echo joins, three channel overwrites, one explicit drain/coalesce, and one proof expiry. At the example gap, local Android read spacing was 373.603 ms and PC successful submission spacing was 376.652 ms. This particular example identifies a Receiver-side delay because the injection and discarded feedback are recorded. It does not establish the cause of prior physical gaps.

### Performance measurements

The following are Linux synthetic trials, with actual authenticated TLS/UDP and simulated output. Two eight-second trials per build at a 60 Hz input target were alternated. CPU is percent of one logical core for the full test process, including the synthetic phone and bridge. Memory is the process measurement at the end of each interval. It is not peak memory on Windows.

| Measurement | Baseline | Recorder |
| --- | ---: | ---: |
| Receiver packets in measured interval | 501, 501 | 496, 501 |
| Process CPU | 47.15–51.42% | 43.34–57.95% |
| Managed allocations | 166.3–171.3 KiB/s | 160.1–168.9 KiB/s |
| Process RSS | 76.8–76.9 MiB | 77.1–77.4 MiB |
| Managed live estimate | 3.6–3.7 MiB | 7.0 MiB |
| Feedback read spacing, P95 | 65.920–66.703 ms | 65.805–66.706 ms |
| Feedback read spacing, P99 | 67.358–75.109 ms | 69.724–94.636 ms |

Separate actual output-writer trials used a fake backend, with the shared flight lane enabled only in the candidate. CPU ranged from 6.21–11.59% baseline and 3.50–5.39% recorded. Accepted-to-submit P95 was 0.360–0.772 ms baseline and 0.342–0.421 ms recorded. P99 was 1.535–3.107 ms baseline and 2.853–5.346 ms recorded. The highest observed candidate sample was 48.300 ms. One baseline trial completed only 345 of 480 offered movement reports, while the other three completed 479–480. Scheduling variability prevents attributing these tail differences to the recorder. The old build did not expose feedback scheduler timestamps, so the feedback receipt comparison is not a scheduler-delay A/B. The new exports give scheduler, gate and submit distributions directly.

In a separate warmed HotSpot recorder-only stress, the Android ring handled three 250,000-frame runs with four sender records per frame and a receipt every third frame. Thread CPU cost was 0.226–0.638 µs per synthetic frame. The allocation counter measured zero bytes in those warmed producer loops. This excludes Android runtime, UI, sockets, ZIP compression and OS scheduling. It is not a zero-overhead claim. Forced-contention tests recorded producer drops and validated the loss counters, whereas both example ZIPs reported zero unavailable snapshot rows.

Native Windows/ViGEm, native display notifications, Android share chooser, sustained disk checkpoint cost, device CPU/battery behavior and the original physical failures still require testing on the supplied devices. The Android APK and Windows executables were built and verified, not run on the user's hardware. No production branch or prior release was replaced.

## Change inventory

- `android/app/build.gradle.kts` — Android build version only.
- `android/app/src/main/AndroidManifest.xml` — Private ZIP share provider.
- `android/app/src/main/java/com/drivebench/controller/AndroidFlight.kt` — Background checkpointing and secure share provider.
- `android/app/src/main/java/com/drivebench/controller/ConnectionPolicy.kt` — Attach the sampled session identifier for UI trace correlation.
- `android/app/src/main/java/com/drivebench/controller/ControlCenterPanel.kt` — Export action on the report page.
- `android/app/src/main/java/com/drivebench/controller/ControllerView.kt` — Touch acquisition timing without positions.
- `android/app/src/main/java/com/drivebench/controller/FlightArchive.kt` — Android ZIP encoding and timing statistics.
- `android/app/src/main/java/com/drivebench/controller/FlightRecorder.kt` — Typed Android ring and incident accounting.
- `android/app/src/main/java/com/drivebench/controller/MainActivity.kt` — Lifecycle, sensor and actual Resume presentation markers and share actions.
- `android/app/src/main/java/com/drivebench/controller/PhoneLink.kt` — Sender, feedback, TLS and lifecycle correlation.
- `android/app/src/main/java/com/drivebench/controller/SessionCoordinator.kt` — Proof decisions and Resume/recovery events.
- `android/app/src/main/res/xml/flight_exports.xml` — Restrict provider to the diagnostic cache directory.
- `android/app/src/test/java/com/drivebench/controller/FlightRecorderTest.kt` — Android recorder and proof regressions.
- `docs/FLIGHT-RECORDER.md` — Architecture, schema, procedures and verification.
- `src/DriveBench.Core/FlightJournal.cs` — Bounded background checkpoints and retained Host snapshots.
- `src/DriveBench.Core/FlightRecorder.cs` — Typed Receiver ring, incident summaries and export schema.
- `src/DriveBench.Core/HostProgressTrace.cs` — Shared bounded Host history and additional watchdog markers.
- `src/DriveBench.Host/DriveBench.Host.csproj` — Windows binary version only.
- `src/DriveBench.Host/OutputLoop.cs` — Output worker wait, submit, readback and commit markers.
- `src/DriveBench.Host/Program.cs` — Host frame markers or focused test entry points.
- `src/DriveBench.Receiver/DriveBench.Receiver.csproj` — Windows binary version only.
- `src/DriveBench.Receiver/MainWindow.xaml` — Windows Export Diagnostics and build labels.
- `src/DriveBench.Receiver/MainWindow.xaml.cs` — ZIP export, journal lifetime and power notifications.
- `src/DriveBench.Transport/HostConnection.cs` — IPC sequence joins and pre-termination Host snapshot.
- `src/DriveBench.Transport/ReceiveWorker.cs` — Queue overflow observations.
- `src/DriveBench.Transport/RemoteReceiver.cs` — Ingress, feedback stages, session and recovery observations.
- `tests/DriveBench.NetworkTests/FlightChecks.cs` — Receiver/Host recorder and authenticated example tests.
- `tests/DriveBench.NetworkTests/FlightWorkload.cs` — Synthetic 60 Hz Receiver and actual output worker comparison.
- `tests/DriveBench.NetworkTests/LoopbackOutputHost.cs` — Inject shared progress map in watchdog tests.
- `tests/DriveBench.NetworkTests/Program.cs` — Host frame markers or focused test entry points.
- `tools/flight/correlate.py` — Cross-device identity join and local timing comparisons.
- `verification/flight-recorder/AndroidRingWorkload.kt` — Warmed HotSpot ring benchmark.
- `verification/flight-recorder/MakeAndroidExample.kt` — Replay authenticated sample receipts through Kotlin coordinator.

The source archive manifest was regenerated. Protected wire, admission constants and input control implementation files were checked against the 0.3.32 / 0.3.14 / 0.3.15 source snapshot.

APK signer certificate SHA-256 `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`.
