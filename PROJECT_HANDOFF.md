> Historical handover. See [the current baseline](README.md) for 0.4.0 development.

# DriveBench 0.3.59 USB compatibility and portable Windows ZIP

The first physical IPv4 USB attempt selected rndis0 and failed before TCP connect because the phone returned ENOPROTOOPT from SO_BINDTOIFINDEX. Receiver 0.3.35 and Android 0.3.59 default to scoped IPv6 link-local when the USB adapter has that address. IPv4 still requires a matching public USB Network or supported kernel pinning. See the [USB setup and prerequisites](WIFI-GETTING-STARTED.md#connect-by-usb).

The portable Windows ZIP has a native launcher and a short readme at the root. The Receiver, Host 0.3.27, Capture 0.1.5 and their shared self-contained runtime reside in app/. ViGEmBus remains a Windows system driver. CI verifies the final extracted ZIP, shared runtime, executable paths, Host startup/retirement and missing-driver handling when the runner has no driver. Application data remains in the same Windows profile. Diagnose from tools/Record-DriveBench.cmd.

# DriveBench 0.3.58 direct USB tethering

Android 0.3.58 and Receiver 0.3.34 support a mode-selected USB tethering link using the same pinned TLS, UDP, safety, Host output, and capture pipeline. Android pins both sockets to a single tethering interface before dialing. Windows binds to a USB-enumerated network adapter and restricts UDP to it. The TLS handshake verifies that the peers selected the same transport. Keep physical compatibility and the wired performance comparison separate from automated coverage. See the [USB setup](WIFI-GETTING-STARTED.md#connect-by-usb) and [wired baseline](tools/latency/README.md#establish-a-wired-baseline).

# DriveBench 0.3.57 pairing diagnostics and PC hotspot investigation

Android Preview 0.3.57 (60) adds the last failed pairing stage, exception types and Wi-Fi request history to explicit diagnostic ZIPs, even before a traffic session exists. The standard release includes Receiver 0.3.33, Host 0.3.26 and Capture 0.1.5. The matched physical replay found Wi-Fi retries on all 81 long arrivals in the PC hotspot disturbance and a separate Host completion gap with fresh frames available. The evidence and two targeted follow-ups are in the [latency guide](tools/latency/README.md#pc-hosted-hotspot-replay).

# DriveBench 0.3.56 full-path investigation

Android Preview 0.3.56 (59), Receiver 0.3.33, Host 0.3.26 and Capture 0.1.5. Before exposing the real Host as ready, its exclusive owner requires an XInput observation matching the entire neutral report. The one-time ViGEm workaround requires two identical reads of the known enumeration signature from the assigned slot. It submits that same already-visible state and immediately submits neutral to change the driver cache. Startup fails if a neutral read cannot be obtained within the startup budget. Ongoing report observation, output deadlines and watchdogs retain their existing policies. The installed driver file version, slot and result are recorded in the Host startup log.

Closing the Receiver window immediately disarms the session and gives its existing authenticated TLS writer up to 350 ms to send a terminal acknowledgment with the optional `closeCause` value `receiverClosing`. Older controllers still understand the terminal acknowledgment. An unexpected transport failure has separate reconnect guidance. Android retires the service, Wi-Fi request and sockets through the existing connection owner and keeps the saved pairing.

The December 2 recording separates a bidirectional delivery problem from a local Host completion pause. The replay and controlled follow-up are in the [latency guide](tools/latency/README.md#december-2-full-path-replay). Capture 0.1.5 starts its deadline independently of console input and requests Packet Monitor stop before exporting.

# DriveBench 0.3.55 interruption investigation

Android Preview 0.3.55 (58), Receiver 0.3.32 and Host 0.3.25. Receiver startup without a phone no longer follows the active-output interruption path. The Host reports pending player assignment, native verification failures, and actual mismatches separately. Matched Windows components carry verification in a versioned shared snapshot. The original 40-byte pipe status remains compatible and has less detail.

The December 2 physical test on 0.3.54 reported both interruptions and phone feedback warnings. It included a 136.636 ms socket gap followed by an input burst and a separate 53.757 ms post-read queue wait. The reported 3.107 s recurrence over one stretch and the cause of the screenshot's XInput warning are unresolved. The November 29 independent Windows capture confirms pre-socket batching for 26 matched events in that recording. Use the matched 8–10 minute procedure in the [latency guide](tools/latency/README.md) to correlate capture, admission, output and return feedback before making timing changes.

# DriveBench 0.3.54 audit follow-up

Android Preview 0.3.54 (57), Windows Receiver 0.3.31, and Host 0.3.24 retain the automatic-controls and Start/Menu protocol. The Receiver clears its admission proof during safe replacement while the released phone stays paired. A genuine active-output fault remains terminal. Android uses fresh measured gyro neutral for a new grant and applies a 20 ms time-based smoothing constant. Windows displays submitted and observed output separately and supports explicit renewal of its pairing identity. See [Wi-Fi setup](WIFI-GETTING-STARTED.md) and [Android verification](android/README.md).

# Start/Menu and gyro calibration — Android 0.3.52, Receiver 0.3.30, Host 0.3.23

The cockpit icon uses dedicated Xbox Start/Menu via a new negotiated button format. Automatic activation and the connection-scoped Wi-Fi request keep their existing rules. Reversing Android's landscape orientation retires the previous gyro center and requires a fresh calibration. The actual sensor schedule and long-session drift still need physical measurement. The November 29 capture showed no increase in 50 ms gaps across the three complete two-minute armed windows. The detailed replay, coverage boundaries, and physical procedure are in [the latency guide](tools/latency/README.md#gyro-and-long-session-audit).

# Automatic controller activation — Android 0.3.51, Receiver 0.3.29, Host 0.3.22

The 0.3.50 cockpit replacement moved manual Arm into the connection menus. First pairing and saved-PC reconnect still waited for that action. The previous foreground restoration only covered sessions that had already been driving. This release makes the authenticated session the source of driving intent. The foreground sender proposes Arm after readiness and fresh neutral evidence. Only the exact expected epoch grant can let a new input generation start. Temporary neutralization preserves the connection, while terminal faults retire it and report a reconnect reason. The Wi-Fi lease remains connection-scoped.

The cockpit icon supplies Xbox X. Companion versions negotiate the new meaning explicitly. Game binding and device behavior need physical verification. Normal release delivery contains one latency-enabled APK plus the matching Windows bundle. See [Android README](android/README.md), [Wi-Fi protocol](WIFI_PROTOCOL.md), and [Setup](WIFI-GETTING-STARTED.md).

# Historical records

# Current record65 — Idle output wait scheduling

Receiver 0.3.14 / Host 0.3.15 with Android Preview 0.3.31 at 60 Hz. Read `IDLE-OUTPUT-0.3.14.md`. Three physical 0.3.13 idle watchdog failures had stale actual completion, submission and readback ages. The 0.3.14 host reproduced the marker pattern under controlled managed worker starvation. The precise physical Windows trigger remains unproven. The writer now waits on a dedicated thread with direct cancellation, input and optional precise movement timer signaling. The existing freshness, 150 ms watchdog and Resume rules are preserved. No agents unless asked.

Windows ZIP SHA-256 `f1a07a195f655f013c8fecf04123aed8a4d94f2016cd71c086d25f485188e847`. Both Windows x64 publishes, 12 isolated cold tests, actual idle backend stall watchdog, 20 production output-loop reconnects, 120 lifecycle cycles and 21 Core checks passed. The known Linux hold assertion reproduced on both versions. Native Windows confirmation is pending.

---

# Current record64 — Actual completed-report supervision

**Candidate** Receiver 0.3.13 / Host 0.3.14 with Android Preview 0.3.31 at 60 Hz. The physical 0.3.12 log confirms two startup kills with output completions 17.2/10.4 ms old while received status was 169.4/159.7 ms old. The old watchdog supervised delayed status transport. The exact Windows timer, kernel I/O or thread-pool cause of each stalled status task remains unproven.

**Correction** Matched Windows peers publish the existing full HostStatus directly from the output writer after Submit and readback return. A bounded revision-checked shared snapshot feeds the same epoch/status path before the existing 150 ms watchdog decision. New peers use this completed-report status channel, with the original pipe publisher retained for compatibility. Source admission, 40 ms packet age, 200 ms source hold, Stop/Suspend, manual Resume and input pipe bytes are preserved. Diagnostic fault timing is now fully published before the failure flag. See `STATUS-PROGRESS-0.3.13.md`.

**Verification** Locked self-contained win-x64 publishes passed. Fault injection reproduced a pipe-only watchdog trip during recent output. Corrected tests passed blocked/unscheduled reverse status, blocked forward input expiry, genuine Submit/readback stalls, 20 real TLS/UDP reconnects through the actual output loop, 50,000 coherent copies and zero allocation for 1,000 warmed copies. The existing 120-cycle suite, 300 watchdog/epoch cases, 21 Core checks, output-loop suite, capture/rate tests and five analyzer tests passed. The canonical network suite still hits the pre-existing Linux hold assertion; a separate continuation passed 148 checks. Android debug build and all 234 JVM tests passed. Native Windows/ViGEm validation is pending.

**Resume presentation** The brief disabled state is consistent with the current 100 ms neutral proof expiring and refreshing in the same paused epoch. A new regression verifies it without any Android production change. Keep the installed Preview 0.3.31 APK.

**Windows ZIP SHA-256** `9ce9cc253309797d703e3450878315572aff459da6ab5806d6aef65ecbfaba6a`

---

# Current record63 — Reconnect watchdog and output ownership (10 November 2026)

**Candidate** Windows Receiver 0.3.12 / Host 0.3.13, Android Preview 0.3.31 at 60 Hz. `DriveBench-receiver-timing(8).log` records nine PC watchdog process terminations, three before any phone session or UDP receive and others with recently received UDP. Hotspot instability can still contribute separately. Field trigger within the PC output/status path is unproven.

**Fix** The existing watchdog commits its decision under the host status lock. Host expiry and disarm are one epoch operation. Receiver lifecycle events require the installed host's identity under the receiver gate. Replacement requires confirmation that the old PID exited. The recovery budget, protocol, 40 ms packet age, 200 ms source hold, and 150 ms watchdog are preserved. Optional `DRIVEBENCH_WATCHDOG_TRACE=1` logs independent host progress ages and PID at a fault, including before pairing. See `RECONNECT-WATCHDOG-0.3.12.md`.

**Verification** Windows self-contained locked publishes passed. 120 real TLS/UDP reconnect cycles, 300 watchdog/epoch ordering cases, healthy idle, withheld feedback and genuine stall simulations, and real child retirement passed. Output loop, core and focused network checks passed. The canonical full network run stops at the existing Linux 120–150 ms hold assertion. A separate continuation passed the 148 other checks. Fresh Android debug build and JVM unit suite passed. Native Windows/ViGEm repro is pending.

**Windows ZIP SHA-256** `2a5667604acfd87fd3d8e87fdcc3579c18c3bdfcf44d491f0668e7648aa4722b`

---

# Current record62 — Windows output wait experiment (10 November 2026)

**Candidate** Receiver 0.3.11, Host 0.3.12, Android Preview 0.3.31 at 60 Hz. The prior Receiver binary, Android source, wire/IPC protocol, authentication, 40 ms packet age, 200 ms source hold and 150 ms watchdog are preserved. Managed wait remains default. Use `DRIVEBENCH_PRECISE_OUTPUT_WAIT=1` before launch for the Windows high-resolution movement wait. The same 8 ms movement spacing floor, neutral barrier and latest-frame coalescing still apply. Only a waiting fresh frame can request a precise wake.

**Investigation** Across two physical 60 Hz captures, host-read-to-call was the largest stage for 310/363 matched submissions over 8 ms. Of 297 consecutive-frame host waits at least 8 ms long, 296 started before the prior movement spacing floor. Replayed total P95 was 7.739/8.529 ms and P99 15.305/15.320 ms. ViGEm calls and IPC still produced separate outliers. New sidecar fields split report selection from backend time and record precise wake count. See `PC-OUTPUT-LATENCY-0.3.12.md`.

**Verification** Both locked win-x64 builds published. Linux Core, production output loop, authenticated loopbacks and analyzer checks passed. The canonical network suite stops at the pre-existing 120–150 ms Linux hold assertion. A separate continuation passed 148 other checks. Linux dry-run comparison exercised managed fallback. Native precise scheduling, CPU, and ViGEm A/B are pending. Follow the paired 30-second 60 Hz capture in the bundled `LATENCY-CAPTURE.md`.

**Windows ZIP SHA-256** `0ae53fec01a6aaba7c4a68f71dcfaf82987d18ed37c63a0a08389931ca7c8cf4`

---

# Current record61 — UDP transmission-rate experiments (9 November 2026)

**Candidate** Android Preview 0.3.31/code34 with the existing Windows PC 0.3.11. Control Center → Advanced & Diagnostics offers 60 Hz (default), 90 Hz, and 120 Hz. The preference persists. The one sender adopts it on the next wait without restarting the session or its sequence. An already pending wait completes as scheduled. 60 Hz keeps the original 16.667 ms fixed delay after each attempt. At higher rates, the monotonic pacer compensates for at most one eighth of a period of work. It skips elapsed slots and does not enqueue frames. Each attempt reads the latest snapshot with the original source timestamp. Receiver, host, handshake, authentication, packet bytes and 40 ms packet-age/200 ms source-hold policies are preserved.

**Linux synthetic test** Three four-second runs per rate in rotated order after warm-up used the production pacer, authenticated Android codec, actual local UDP, the existing Android CSV schema, and a simulated 16 ms publisher. All 712/1,071/1,421 sent packets reached the test socket. Values are median/P95/P99/maximum in milliseconds.

| Setting | UDP submission gap | Sender wake gap | Source age at submission | Reused snapshots | Sender CPU range, % of one logical core |
| --- | --- | --- | --- | --- | --- |
| 60 Hz | 16.865 / 16.995 / 17.163 / 20.548 | 16.866 / 17.003 / 17.180 / 20.542 | 8.105 / 15.375 / 16.098 / 21.104 | 2/712 | 0.73–0.96 |
| 90 Hz | 11.209 / 11.343 / 11.672 / 13.369 | 11.206 / 11.262 / 11.475 / 12.156 | 8.209 / 15.514 / 16.116 / 24.660 | 328/1,071 | 0.99–1.16 |
| 120 Hz | 8.420 / 8.523 / 9.045 / 14.948 | 8.420 / 8.475 / 8.981 / 12.919 | 8.005 / 15.345 / 15.976 / 18.254 | 676/1,421 | 0.94–1.13 |

No synthetic sender gap was shorter than 75% of the target period. Local receipt gap median/P95/P99/max ranges across the three runs were 16.854–16.881/16.964–17.148/17.115–19.843/17.317–20.582 ms at 60 Hz, 11.200–11.216/11.329–11.410/11.497–11.868/12.109–13.375 ms at 90 Hz, and 8.419–8.422/8.524–8.698/8.661–11.438/8.870–14.931 ms at 120 Hz. This is Linux scheduler, codec and socket evidence. It excludes Android radio, Windows input/ViGEm, game polling and physical-device CPU or battery behavior.

**Physical 60 Hz reference** Replayed the provided Android 0.3.30 / PC 0.3.11 capture with the updated analyzer. Android submission gaps were 17.062/17.715/17.914/18.381 ms. Armed oldest input-source age was 11.916/19.536/26.154/31.113 ms. PC authenticated arrival gaps were 17.185/22.691/31.205/46.348 ms. Touch callback to first ViGEm submission was bounded at 5.579–13.663 ms median, 17.396–25.605 ms P95, 22.652–31.038 ms P99, and 34.217–42.066 ms maximum. Zero Android and 247 PC gaps were below 75% of the nominal period. Two of 8,016 armed sends reused the preceding snapshot. These are capture-window measurements, not a physical rate comparison. Phone/PC CPU, recovery comparison, arrival jitter and touch-to-ViGEm results at 90/120 Hz are pending matched device runs.

**Network verification** The unchanged receiver passed authenticated Linux loopback for 60→90→120→60 with held input and the same epoch. Silence at 120 Hz neutralized output, and fresh input restored it through the existing recovery epoch. All 21 core checks and four trace analyzer tests passed. The broader network suite hit the previously reproduced 120–150 ms hold assertion after 114 passing checks. The new analyzer preserves existing CSV compatibility and adds arrival gaps, paired spacing variation, short gaps and reused snapshots. For the physical comparison use the exact steps in `tools/latency/README.md`. 60 Hz remains the default.

**Android verification** Signed debug APK and 233 unit tests passed. Android lint reported 0 errors, 15 warnings. The headless cockpit check passed for Advanced rate selection, preference reload, and preservation of the existing armed epoch and neutral settings output. The Windows production and lock files are byte-identical to the 0.3.11 source.

**Signed APK SHA-256** `25ae77914b3ffa4706194dc682963b0cb6c28b698e23092f5198c28419bd74cd`

---

# Current record60 — Event-driven Windows output (9 November 2026)

**Candidate** PC Receiver/Host 0.3.11 with Android Preview 0.3.30/code33. Ordinary fresh input wakes the independent output writer. One latest-movement mailbox coalesces bursts with an 8 ms movement spacing limit. An urgent neutral barrier precedes later movement for Stop/Suspend, expiry, epoch transitions, and an armed neutral release of a selected non-neutral report. Timed waiting uses the original source deadline and a 40 ms backend probe when idle. Status reports still reflect completed backend submission and readback. No Android, UDP formats, admission thresholds, 200 ms source hold, or 150 ms process supervision changes.

**Physical baseline replay** On 3,791 matched Windows/ViGEm frames, median/P95/P99/max in ms was 0.110/0.256/1.209/16.472 for accepted input to pipe write call, 0.201/0.464/1.406/40.360 for pipe call start to completed host read, 7.672/14.959/15.902/39.557 for host read to backend call, 0.150/1.086/2.142/38.504 for the backend call, and 8.448/15.805/17.419/56.628 end to end from accepted input. Stage quantiles are separate and do not add. These are from 0.3.10, before the change.

**Watchdog** The earlier 150 ms process watchdog fired with a UDP receive only 8.4 ms old in the 5 November receiver log. That log identifies stale observed completion and cannot distinguish a backend stall, status delivery delay, or process scheduling stall. 0.3.11 adds last completion and last status receipt ages and supervisor gap to the receiver's watchdog record. The opt-in host trace separates backend return from completion after readback. Process-kill tail coverage can be incomplete.

**Synthetic scheduler A/B** On Linux with an in-memory backend and 360 movements at about 60 Hz per run, the old 8 ms periodic algorithm had medians 4.150–4.185 ms, P95 8.251–8.252 ms, and 761 backend calls per run (345–353 distinct inputs submitted). The production event-driven loop had medians 0.006–0.010 ms, P95 0.025–0.034 ms, and 362 calls per run (all 360 movements). Measured from the test harness handing the frame to the host to the in-memory submit. This excludes the pipe and Windows driver and cannot quantify the physical improvement.

**Verification** Windows x64 Host and Receiver self-contained publishes passed with locked dependencies. 21 core checks, the focused real output-loop suite, authenticated UDP-to-bridge loopback, and all four analyzer tests passed. A blocked readback does not advance completion, a burst coalesces behind the neutral barrier, and silence releases at the existing deadline. The full network suite reached the same 120–150 ms hold assertion on baseline and candidate in this environment (113 baseline passes, 114 candidate passes before it). This Linux environment disallows AF_UNIX needed by .NET named pipes. Windows/ViGEm A/B is pending. The procedure is in `tools/latency/README.md` and bundled as `LATENCY-CAPTURE.md`.

**Windows ZIP SHA-256** `1df84092112483e471b815a07e3ad695066a99249f3432bed5274785e2d75de2`

---

# Current record59 — Android input publication latency (9 November 2026)

**Candidate** Android Preview 0.3.30/code33 and the existing PC 0.3.10 receiver. Eligible touch moves and releases publish on the input looper during dispatch. Gyro capture remains on the sensor thread with one pending main-looper notification and a latest-sample mailbox. The 16 ms fallback refreshes stationary or idle input. Touch handling reuses the calculated output for haptics and rendering.

The sender still samples one latest immutable snapshot at the existing approximately 60 Hz cadence. No PC files, wire and sender paths, freshness thresholds, gyro filter math, Adaptive 2D mapping, or trace format changed. Cancellation and focus loss use the original stop path, and stale positions remain rejected.

**Baseline replay** The same analyzer on the physical 0.3.29 Android CSV reports touch callback to publication median/P95/P99/max of 5.193/8.886/15.081/17.456 ms (6,571 records). Armed oldest source age at submission is 18.169/30.360/36.658/47.568 ms (8,100 sends). The prior 18.045 ms median included neutral sends. Sender wake gaps are 17.066/17.780/18.000/18.595 ms (8,191 gaps).

**Device A/B** Candidate latency, sender timing stability, and CPU are pending comparable physical runs. The exact capture and CPU procedure is in `tools/latency/README.md`. Use matched Touch and Gyro runs separately with the same PC receiver, setup, and input workload.

**Verification** Signed debug APK, 229 Android unit tests, and lint passed (0 errors, 15 warnings). Five additional headless cockpit checks passed for same-dispatch touch publication and release, stale move and cancellation, stationary fallback, latest gyro delivery, and retired sensor callbacks. The four latency analyzer tests passed, and 65 PC, wire, sender, and trace files matched the baseline byte for byte.

**Signed APK SHA-256** `4706b592028c2c86dc9fade7922fee98f49014443bc0dd8197a982aff9ac19c6`

---

# Current record58 — End-to-end input latency diagnostics (9 November 2026)

**Candidate** Android Preview 0.3.29/code32 and the Windows x64 PC 0.3.10 latency build. Use `tools/latency/README.md` for capture instructions and the measurement boundaries. The Windows bundle includes the same instructions and Python report tool.

Android records eligible touch callbacks, snapshot publication, sender wake and source age, packet encoding, and the successful UDP send call. PC records socket receipt, queue and lock wait, authentication and admission, pipe handoff, host receipt, and successful backend submission. The report joins existing session and UDP sequences to existing pipe sequences using sidecar metadata. It reports median, P95, P99, and maximum with sample counts. Cross-device times are ranges from the existing authenticated four-timestamp exchange, including clock uncertainty and drift. ViGEm submission and dry-run have separate labels.

Capture is opt-in and bounded. Windows checkpoints periodically in the configured directory. Android uses Start, Stop, and Export in Control Center → Advanced & Diagnostics. Wire and pipe formats, pairing, input leases, timeouts, and recovery behavior are preserved.

**Verification** Signed Android APK and all 227 Android unit tests passed. Android lint reported zero errors and 15 existing warnings. Windows Receiver and Host self-contained win-x64 publishes passed with locked dependencies. All 21 Core checks and four analyzer tests passed. The focused authenticated UDP/bridge loopback and the concurrent 8,192-record cap check passed. In one short loopback, socket read to admission queue wait was 0.034 ms median and 0.893 ms P95/P99/max (16 samples). Socket read to accepted input was 0.051 ms median and 1.937 ms P95/P99/max (16 samples). These figures cover local Linux test boundaries.

The broader network suite hit the same existing 120–150 ms hold assertion in this environment on both the original and instrumented source. The instrumented suite passed 113 checks before that assertion with tracing off and on. Native named-pipe execution was blocked by the Linux environment. A physical phone, Windows ViGEm and game session remain unmeasured.

**Signed APK SHA-256** `220c6f1f3aa06ea5ae64df8b99a0b7b6298033e3ae2e31ec4804dbe9c6627f06`

**Windows ZIP SHA-256** `122792e6574c1742e2c936d24497ea17065fa38af262726a7523600f88c90b77`

---

# Current record57 — Same-window Settings (8 November 2026)

**Candidate** Android Preview 0.3.28, code 31, with PC receiver 0.3.10.

Control Center and the diagnostics opened from it now use a modal view inside the cockpit Activity. They share the cockpit window token. This removes the inter-window focus handoff and its 200 ms workaround. The settings sections, controls, preferences, panel width and slide-in are retained. Diagnostics open as an in-panel page with Copy, Close and Back. Closing the panel removes it immediately and restores cockpit keyboard and accessibility navigation.

Opening the panel releases held gestures, clears the old Android touch targets, and publishes fresh neutral controls on the same armed session. The scrim consumes touches outside the side panel. Closing accepts a fresh touch stream and preserves gyro calibration. An already-paused session remains paused. Offline Practice remains available. Real window focus loss, app backgrounding, link loss, manual Stop, and explicit mode changes or recentering retain their safety behavior.

The layout and focus changes are in MainActivity.kt and ControlCenterPanel.kt. The separate ControlCenterDialog.kt and its window animation resources were removed. The packet and receiver paths and the input and recovery deadlines are preserved.

**Verification** Signed debug build, 225 unit tests and 14 headless Android checks passed. The checks cover repeat opens and closes, shared window tokens, active Touch and Gyro, in-panel diagnostics, Back, accessibility and safe insets, held touch release, real focus loss, neutral disabled snapshots, manual pause, Offline Practice, recovery, backgrounding, and explicit recalibration. Lint reported zero errors and 15 existing warnings. Evidence and the headless test source are in verification/settings-overlay-0.3.28.

Physical-phone and live PC receiver verification remain pending.


**Signed APK SHA-256** `c148d13a1a0bbebda54d6bb2ffcfc3c5c34b968b6b8ef2a7d27d736b84b60a85`

---

# Current record56 — Settings session continuity (8 November 2026)

**Candidate** Android Preview 0.3.27, code 30, with PC receiver 0.3.10.

Opening Control Center releases existing touch ownership, clears Android's old touch targets, and immediately publishes neutral controls on the running session. The modal blocks cockpit touch events. The existing input looper continues producing fresh neutral snapshots while Settings or its diagnostics dialog is active. Closing Settings preserves the current session phase and gyro calibration. Existing manual pauses remain paused, and Offline Practice stays available.

The Activity recognizes focus on its Settings and diagnostics windows as app-owned focus. The brief transfer between those windows has a bounded 200 ms UI grace period with neutral output. True external focus loss, backgrounding, recovery timeouts, and connection failures retain their safety paths. Explicit steering-mode changes and gyro centering retain their existing reset and stop behavior. Transport, packet format, source validity checks, recovery thresholds, receiver, and control math are preserved.

Production changes are in MainActivity.kt and the Android version metadata. No new runtime dependencies were added.

**Verification** Signed debug build, 225 unit tests and nine headless Android checks passed. The headless tests use Android window focus events and a simulated PC session. They cover fresh armed-neutral publication, immediate held-pedal release, released offline steering, touch isolation and fresh contact after close, manual pause, gyro calibration and diagnostics focus, recovery and timeout, link failure, external focus loss, bounded focus handoff, and explicit mode/center safety. Lint reported zero errors and the same 15 existing warnings. Evidence and the headless test source are in verification/settings-session-0.3.27.

Physical-phone focus behavior and a live PC receiver session remain pending.


**Signed APK SHA-256** `ccc440ac918e57eec2f9243f9ffab58e8df575c804e69cdbadbbea5a07a0bf1e`

---

# Current record55 — Cockpit Full-Surface final verification (8 November 2026)

**Candidate** Android Preview 0.3.26, code 29, with PC receiver 0.3.10.

The cockpit ends with the live STEER, THROTTLE and BRAKE row. Version 0.3.25 already removed the operational footer and full-screen pause overlay. This pass removes the remaining 2 dp of extra bottom padding in MainActivity.kt. The system's safe bottom inset remains. The driving surface fills the reclaimed space in both modes. The Android version metadata is in android/app/build.gradle.kts.

| Landscape viewport | 0.3.24 with footer visible | 0.3.25 | 0.3.26 |
|---|---:|---:|---:|
| 480 × 240 dp | 204 × 101.7 dp | 204 × 118 dp | 204 × 120 dp |
| 480 × 270 dp | 204 × 155.7 dp | 204 × 172 dp | 204 × 174 dp |
| 640 × 320 dp | 284 × 205.7 dp | 284 × 222 dp | 284 × 224 dp |
| 800 × 360 dp | 364 × 245.7 dp | 364 × 262 dp | 364 × 264 dp |

Dimensions are per pad and apply to both modes. Android 15 xxhdpi measurements used simulated display cutout and 24 dp bottom gesture insets. The 480 × 240 dp profile also used a 24 dp top inset. Android 14 mdpi measured the same final dimensions with different rounding on the old text footer. In 0.3.24 when the footer was hidden, pad dimensions matched 0.3.25.

The layout changes only the usable lower edge. Input starts are assigned to the existing pad roles by bounds. Held pointers keep ownership and output is calculated from calibrated dp displacement. Live MotionEvent replays matched 0.3.24 and 0.3.25 at equivalent travel. These covered both Touch throttle directions and crossover, neutral haptic triggers, and Gyro brake priority and throttle rearm. A resize with two held contacts retained identity and produced no extra neutral pulse.

The header shows the pause reason and Resume. Pause rejects new pad input and returns neutral output. Simulated recovery rejected cached armed output and preserved the held contact when a fresh recovery epoch was admitted. Diagnostic reports and control, transport and receiver code are preserved.

**Verification** Signed debug APK, 225 standard tests and six headless Android checks passed. The layout matrix covers 80 combinations across both modes, five connection states, four viewports and two Android density profiles. It verifies a single telemetry row, no extra space beneath it within the safe area, readable HUD text, and 48 dp header actions. Lint reported zero errors and the same 15 existing warnings. Evidence is in verification/full-surface-0.3.26.

Real phone rendering and thumb comfort, OEM insets, actual haptic feel and gyro sensor behavior, and a live PC receiver session remain pending.


**Signed APK SHA-256** `d216684f924b566abce125d3d3135363bb47a79da93bd42431dd9cf39a8e1e1d`

---

# Current record54 — Centralized Contextual HUD (8 November 2026)

**Candidate** Android Preview 0.3.25, code 28, with PC receiver 0.3.10.

The existing 48 dp header displays a single contextual notice in its center. Connection status remains in the left region. Operational notices previously in the footer, the gyro canvas, and cockpit toasts now use the HUD. The paused overlay was removed. The pause reason and next action stay visible in the header. Steering and pedal legends stay on their respective pads, and detailed diagnostics remain in the existing reports.

The HUD reads the existing connection, control, and calibration state. A safety warning takes precedence over an action-required prompt, first-use guidance, or confirmation. Gyro confirmation lasts up to 1.5 seconds. The first-use steering tip can show for up to four seconds after calibration and when the cockpit is available. After it is shown and preempted, it does not replay. Calibration retry and pairing validation notices use three-second UI windows. These windows run on the existing readout refresh using the UI clock.

The changes are in CockpitGuidance.kt, MainActivity.kt, ControllerView.kt, strings.xml, CockpitGuidanceTest.kt, and the Android version metadata. The controller math, input publication, network policy and transport, receiver, and existing control state transitions are preserved.

**Verification** The signed debug build and all 225 standard tests passed. Lint reported zero errors and matched the 15 existing warnings. Three headless Android checks exercised Offline Practice, normal driving, gyro calibration and expiry, Stop and Resume, feedback interruption and automatic recovery, and Control Center open and close. Android 14 mdpi and Android 15 xxhdpi checks at 480 × 240 dp verified the reserved header region with simulated cutout and gesture insets. The captures and build evidence are in verification/cockpit-hud-0.3.25.

Physical-phone rendering and live receiver behavior remain pending. This stage ends with message routing and presentation.


**Signed APK SHA-256** `936559ca96e5c430ce65057a21329fe7051adf3ad57f4eee2bc6b26c37721290`

---

# Current record53 — Cockpit Header Part 1 (8 November 2026)

**Candidate** Android Preview 0.3.24, code 27, with PC receiver 0.3.10.

The 48 dp landscape strip now has an explicit connection region, a flexible center region, and a fixed-width group of icon actions. Connection chip faces start 2 dp below the safe top edge, up from 6 dp for Connect and 9 dp for status chips. Safe insets and panel bounds are preserved. Pause, Resume, Recenter and Settings use 36 dp faces inside 48 × 48 dp targets. Pause uses a red glyph on the shared dark surface. Resume occupies the same slot and stays disabled until the existing session policy permits it. The existing gyro guidance points to the target icon. The diagnostics footer stays in place for this stage.

The production edits are in MainActivity.kt, strings.xml, the four cockpit icon drawables, and the Android version metadata. The Stop/Resume and gyro handlers match 0.3.23. Input surfaces, gesture mapping, packet paths and PC receiver files also match 0.3.23.

**Verification** The signed debug build and all 219 standard tests passed. Lint matched the 15 previous warnings and reported zero errors. Four headless Android checks covered Touch and Gyro layouts at 480 × 240 through 800 × 360 dp, mdpi and xxhdpi, and simulated cutout and gesture insets. Click replay exercised Connect, Settings, gyro calibration, Stop, the disabled waiting state, and Resume with a simulated receiver acknowledgment. Logs, layout measurements and captures are in verification/cockpit-header-0.3.24.

Physical-device rendering and a live PC session remain pending. This stage ends with the header layout and action styling.


**Signed APK SHA-256** `bf3848026d9f58bee25ca199cbca8e492c3524c56a9d911461b19fd1b9533877`

---

# Current record52 — Full-Surface final QA (8 November 2026)

**Candidate.** Android Preview 0.3.23/code26 for PC 0.3.10. Final audit reproduced an inset-triggered steering and pedal jump in 0.3.22. Only the held touch coordinates are translated when the surface origin moves. The driving layout and the underlying session, safety, mapping and haptic paths stay as established in the earlier stages.

**Verification.** 219 JVM tests across 26 suites passed. Lint matched 15 baseline warnings. The signed APK SHA-256 is `6c0d43e24bf2fb5e7fdb56e420c95e9993b70f6483551c9dbc3d618f1bef125a`. Read COCKPIT_FULL_SURFACE_FINAL_0323.md and verification/full-surface-final-0.3.23 for the visual, gesture and safety audit results and remaining device checks.

---

# Current record51 — Full-Surface Optimization, stage 2 (7 November 2026)

**Candidate.** Android Preview 0.3.22/code25 for PC 0.3.10. Larger Touch and Gyro regions use smaller safe gutters, an 8 dp seam, compact telemetry and an on-demand warning row. Compact captions leave room on short panels.

**Scope.** Equivalent dp displacement still uses the same calibrated control engine, pointer dispatcher, neutral crossover, throttle direction and haptics. The protected connection, settings and PC paths were verified against 0.3.21.

**Verification.** The offline build, 218 tests across 26 suites, lint with the same 15 warnings and the Preview signature passed. APK SHA-256 is `f22f2716994aa933ca75af0f1e7e4fd7a2ff9d32750447935e419dec50ac8db2`. The before-and-after layout model passed. On-device rendering and physical reach remain acceptance checks.

---

# Current record50 — Full-Surface Optimization, stage 1 (7 November 2026)

**Candidate.** Android Preview 0.3.21/code24 for PC 0.3.10. The title-free top strip shows connection status at left, contextual actions at right and a semibold gyro cue based on real calibration. A successful Center briefly confirms calibration. About retains the app name and version.

**Scope.** Routine footer text is gone. Setup, interruptions, pauses and safety guidance still appear. Telemetry uses the freed footer area to preserve the panel height budget. Input, connection and Control Center paths were verified against 0.3.20.

**Verification.** Offline build, 214 tests across 25 suites, lint with the same 15 warnings and the Preview signature passed. APK SHA-256 is `dfa0e988a141be43566da1665bdb58d8f2b6c31c66cd2193c61994db8045ed60`. The compact landscape layout model passed. Native Android UI acceptance remains pending.

---

# Current record49 — Cockpit First Control Center (7 November 2026)

**Candidate.** Android Preview 0.3.20/code23 for PC 0.3.10. The top-strip gear opens a touch-modal slide-in panel. Controls, Pedals, Connection and Advanced & Diagnostics organize existing settings, pairing actions, diagnostics and About. Read COCKPIT_CONTROL_CENTER_0320.md.

**Input and settings.** Opening releases active controls through the existing Stop path and retains the session for manual Resume. Close and Back save the existing preference keys. Center uses the same gyro calibration action after closing the panel. The steering and pedal surfaces and protocol are protected.

**Verification.** The offline build, 210 tests across 24 suites, lint with 15 matching baseline warnings, and the existing Preview signature passed. APK SHA-256 is `cec3bb566131253f3906fa2e6189f57e4eedda6cf4344b69ae14d4f9cab906e0`. The compact layout model passed. Native Android UI acceptance remains pending.

---

# Current record48 — Cockpit First connection strip (7 November 2026)

**Candidate.** Android Preview 0.3.19/code22 for PC 0.3.10. Read COCKPIT_CONNECTION_0319.md. The connection slot is an accented Connect action in Offline Practice and a compact status chip while pairing or in a session. The chip distinguishes setup, Connected, Dry run, Recovering and Feedback lag. A terminal error retains Offline Practice and indicates a link issue.

**Actions.** Existing QR, paste and remembered-PC flows are available while offline. In-progress or live connections offer details and cancellation or acknowledged Disconnect. Pairing entry points verify the live offline state. Existing recovery, Stop, Resume and window-focus safety continue to govern input.

**Verification.** 207 JVM tests in 23 suites passed. The 49 focused tests, lint with 15 matching baseline warnings, debug APK build, offline rebuild and Preview signature passed. Source checks verify the protected controller and receiver paths. The APK SHA-256 is `3e79131bfc2fe2baec4ea1901f67f28df69b8dc06a97a03224e109ae82104574`. The layout model uses default font size at 480 × 270 dp. Phone rendering and a real PC session remain device checks.

---

# Current record47 — Cockpit First, stage 1 (7 November 2026)

**Candidate.** Android Preview 0.3.18/code21 for PC 0.3.10. Read COCKPIT_FIRST_0318.md. The compact strip carries DriveBench, connection status, essential connection action, 48 dp Settings gear, supported Gyro Center and session Stop or Resume. Touch and Gyro buttons are in Your controls, with the version at the bottom. A weighted ControllerView fills the middle. The footer keeps all three percentages and the existing status hint.

**Scope.** MainActivity presentation, Settings icon and label, and Preview version. Same input owner, pad geometry rules, pairing, offline practice, recovery, safety and receiver. This completes only the requested structural stage.

**Verification.** Cached offline debug assembly, lint and unit tests passed in 39.7 seconds. All 205 tests across 23 suites passed. Lint had zero errors and 15 matching baseline warnings. The signed APK uses the existing Preview certificate. Its SHA-256 is `6e9a59b3e7089b66a160b7cdf02758ac2ba1a258bdc3ead96c259ad5aa7a7d7e`. The source budget check covers three compact landscape sizes with modeled insets. Actual phone rendering and grip checks are pending.

---

# Current record46 — Offline Practice (7 November 2026)

**Request and candidate.** Android Preview 0.3.17/code20 adds offline practice to the existing controller layout. It targets PC Receiver/Host/Core 0.3.10. Read OFFLINE_PRACTICE_0317.md and OFFLINE_PRACTICE_0317_BUILD_VERIFICATION.md. The Preview package and signer match the prior build for an in-place upgrade. Prior versioned exports remain available.

**State boundaries.** LinkView derives practice eligibility from terminal connection state. MainActivity runs the existing local touch, gyro and render path. InputPublication only creates a sender snapshot for an established session. Connection attempts clear practice contacts, cancel queued haptics and reset gyro calibration. The existing neutral acknowledgement, Resume and arm-generation handoff govern PC activation. Connected manual pause and recovery retain their original meaning.

**Session retirement.** The explicit Disconnect action uses the existing Stop command and release acknowledgement. PhoneLink closes the sender and sockets before publishing the terminal state. On link failure the existing PC TLS teardown and 200 ms source lease govern output. A still-active recovery never enters practice. The separate historical PC host-progress issue remains unresolved.

**Verified.** The full Gradle test, lint and debug assembly passed. All 205 JVM tests in 23 suites passed, including 14 new offline cases. The focused Kotlin run passed 60. Lint reported the same 15 warnings. Offline assembly passed in 6.6 seconds. The Preview certificate, package, version and archive integrity passed. APK SHA-256 is `8cb3ab7d71d588eb85ba7cc82b5aa3c3ec518b06ef5c660839634927457f4ef6`. The gesture math, native haptics, settings, receiver and wire code and safety thresholds were checked against the baseline.

**Device acceptance.** Launch with Wi-Fi off, use touch and gyro, try both throttle directions and neutral haptics, and check settings. With the receiver, observe neutral output through pairing and activation, then test Stop, disconnection, recovery and Android backgrounding. The tests model these state and packet paths. A native phone and PC receiver run are pending.

**Cache.** Pinned Android tools and dependencies were restored to workspace build-tools/android-cache. Use the workspace manifest and DRIVEBENCH_ANDROID_CACHE with offline-first builds when available. Keep the Preview signing key, SDK and cache separate from the source. Retention is best effort.

---

# Current record45 — configurable Adaptive 2D Throttle Direction (6 November 2026)

**Request and candidate:** user authorized upward/default or downward acceleration, same inward braking, unlimited same-contact switching and safe fresh-touch application. Android Preview **0.3.16/code19**, unchanged PC Receiver/Host/Core **0.3.10**. Read THROTTLE_DIRECTION_0316.md and THROTTLE_DIRECTION_0316_BUILD_VERIFICATION.md. Same Preview signer; install in place. Previous named0.3.15/older exports remain unchanged.

**Algorithm:** ThrottleDirection.UP preserves originY-currentY; DOWN reflects that origin-relative distance before the existing zero clamp,5dp dead zone, travel and response exponent. One mapper with optional direction argument; no output inversion or duplicated controller. All inward fade/brake/crossover calculation text is unchanged. Initial contact remains zero. Touch origins/regions need no geometry change: DOWN starts higher to leave calibrated travel below; direction-aware arrow/guidance/accessibility added. No smoothing or extra latency.

**Safety/application:** ControlEngine direction setter removes only an active Role.PEDALS contact on actual changes, preserving steering/gyro contacts. Existing dispatcher admits only real DOWN/POINTER_DOWN; held-pointer MOVE cannot reacquire. Old-pointer UP cannot release a newer pedal ID. Same-value updates do not reset gestures. ControllerView cancels queued haptics before change and publishes a detached direction-aware graphics snapshot. Normal pedal switching retains the original anchor/contact indefinitely. Existing settings-screen Stop/pause is unchanged; selecting direction makes no network call or reconnect.

**Persistence/UI:** compact native two-option Throttle Direction radio group in Adaptive2D settings. Private controls key adaptive_throttle_direction stores UP/DOWN via apply at each change, independent of Done; startup loads same adapter. Missing/invalid values defaultUP. Existing calibration/haptic/pairing values preserved. Gyro mapping and UI arrows remain upward as before.

**Validation:**191 JVM tests/22suites pass,0failures/errors/skips (168baseline+23new);54focused Kotlin cases pass, including existing and mirrored756Lab vectors, monotonic/exclusive pedals,100continuous cycles/direction, steering/pointer ownership, fresh-touch safety, both-direction haptics/held-throttle correction, gyro/render/persistence. Lint0errors/15identical baseline warnings; full test/lint/assemble success. Final offline assembly 10.1s,37up-to-date tasks. Preview v2signer/package/code19/name0.3.16/API26-target35/VIBRATE/resources/DEX/ZIP verified. APK SHA256 16b29590fb98f7d2311afa2b9acb698654d82e16d0ad93aad007d92976102386.

**Scope:**7existing Android files (mapper/engine/view/render snapshot/settings/resources/version),2new production enum/preference files,2test files. TouchInputDispatcher, neutral detector/native haptic backend/queue/preferences, PhoneLink/wire/PC/safety unchanged. Actual onTouchEvent/inputPulse/input-age guards/gyro body/haptic settings body and remaining brake/curve math text byte-identical. No dependencies or permissions added. Preserve200ms source hold/50ms source freshness,40ms haptic stale guard/60ms cooldown/1dp rearm. Prior separate PC host-progress fault remains unresolved; no network/Host repair claimed.

**Limits/next:** no native phone/Windows/ViGEm/LFS execution or actual Android process restart in this environment. Persistence tests exercise production SharedPreferences adapter against its contract fake with fresh connections. Check comfort/available travel from an appropriate upper/lower anchor, repeated transitions/notches and restart persistence on the phone. Runtime had no prior Android cache; pinned tools restored once, retained at workspace build-tools/android-cache; inspect build-tools/drivebench-android-cache.json, export DRIVEBENCH_ANDROID_CACHE and use --offline when populated. Keep key/SDK/cache binaries separate from source; retention best effort. No agents unless asked.

---

# Current record44 — missed held-throttle notch corrected (5 November 2026)

**User evidence:** Android0.3.14 sometimes misses throttle-to-neutral feedback after a long hold, then brake-to-neutral works. Supplied PC timing(5) log and pasted Android log have4recoveries and a later host-progress stop, but no haptic-event timestamps. Earlier environment was unavailable; this turn restored access and read actual source/log bytes.

**Qualified candidate:** Android Preview **0.3.15/code18**, PC Receiver/Host/Core **0.3.10 unchanged**. Read HAPTIC_CROSSING_FIX_0315.md and HAPTIC_CROSSING_FIX_0315_BUILD_VERIFICATION.md. Same Preview signer; install over existing app, preserving pairing and adjustable haptic preferences. Older named exports/restore files remain unchanged.

**Proven defect/fix:** the detector cleared its remembered active side when both outputs were zero before the geometric boundary. Real mapper downward coast and Float rounding before the exact boundary can cause that zero, losing the pending throttle notch. Actual Kotlin2.1.20/JVM17/JUnit20cases reproduce6failures before, all20pass after. Remove only the premature disarm branch. Remember last active side through pre-crossover zero, consume once at boundary, retain lifecycle/calibration resets. Downward coasting itself remains silent. Initial neutral, lift/cancel, held neutral and jitter stay quiet; no memory carries across contacts. This establishes a code defect, not which un-timestamped path caused the user's exact event.

**Validation:**168AndroidJVMtests/20suites pass,0failures/errors/skips (160baseline+8regressions); lint0errors/15identical baseline warnings; full test/lint/assemble and final OFFLINE build pass (65.7s). Preview signature/package/code/name/API26-target35/VIBRATE/DEX/ZIP verified. APK SHA256 8c4f4d70ed0cf1ababf6fd207a7c22c585c03fffeff4c6f503f635bda5f9317c. Native phone/Windows/motor playback not executed. Retest the exact long-hold gesture on phone before claiming physical fix.

**Scope:** detector branch, existing coast test expectation, new regression test file, Android version, docs/evidence/continuity. Mapper, engine, dispatcher, ControllerView, AndroidNeutralHaptics, pulse queue, haptic settings/preferences/UI/native route, MainActivity, steering/gyro, networking/PC/protocol/safety unchanged. Existing1dp rearm/60ms cooldown/40ms pulse-stale guard and200ms connectionhold/50ms freshness retained. No dependency/permission/UI changes.

**PC evidence:**4suspensions/4completed recoveries, receive overflow0, maxqueue26.235ms/maxwork7.152ms. Host-progress failure at socketage8.392ms, queue0, receive/admission threads alive. Exact host failure cause remains unresolved and is not repaired by this Android change. No haptic causality or WLAN scan/radio cause established. Raw PC log and labeled Android excerpt retained in verification/haptic-crossing-fix-0.3.15/device-run/.

**Cache:** restored environment snapshot lacked both prior cache locations and0.3.14scratch; source was restored from Library checkpoint44 with SHA verified. Pinned tools/deps restored once into workspace build-tools/android-cache; manifest build-tools/drivebench-android-cache.json updated. Reuse via DRIVEBENCH_ANDROID_CACHE, --offline first when populated. Final offline build downloads nothing; retention remains best effort. Keep signing key outside source/SDK exports. No agents unless explicitly asked.

---

# Current record43 — adjustable neutral haptics (5 November 2026)

**Accepted baseline:** the user confirms Android0.3.13 neutral vibration works with Interactive feedback ON and OFF. This supersedes record42's physical-pending status. Preserve that exact native routing. User requested compact adjustable settings, immediate local previews, persistence and honest hardware fallback.

**Qualified build:** Android Preview **0.3.14/code17**, Windows Receiver/Host/Core **0.3.10** unchanged. Read NEUTRAL_HAPTIC_SETTINGS_0314.md and NEUTRAL_HAPTIC_SETTINGS_0314_BUILD_VERIFICATION.md. Same Preview signing certificate; update in place. Prior0.3.13 export/APK and older restore files remain unchanged.

**Settings:** existing Your controls dialog now has Neutral Haptic Feedback, Light/Medium/Strong (amplitudes48/128/224 only when hasAmplitudeControl), and10–30ms duration in5ms steps. Defaults ON/Light/15ms; previous pedal_vibration_enabled OFF selection preserved. Without amplitude control, hide preset choices and explicitly show device-default intensity using DEFAULT_AMPLITUDE; no duration substitution. No usable motor disables adjustments/test with explanation. Duration requests supported on available API26+ motors; no public minimum timing resolution query, so physical precision/feel not guaranteed.

**Immediate/save/preview:** immutable local output settings rebuild effects on the worker, no controller restart/reconnect/network calls. Production NeutralHapticPreferences adapter saves each change with asynchronous apply() and loads the same keys at startup, independently of Done. Enable/change previews one current pulse; OFF/opening is silent. Rapid settings changes coalesce60ms; that delay never applies to live pedal pulses. Disable/dialog/background/surface/detach cancellation prevents stale previews. Native policy selection/send/system reads unchanged from accepted0.3.13. Actual mapping, input publication and gesture detector unchanged; intensity/duration changes do not reset its contacts/notch state.

**Verified:**160JVMtests/19suites pass,0failures/errors/skips (144baseline+16settings/preferences/preview cases); lint0errors/15identical baseline warnings; test/lint/assemble pass OFFLINE in85.4s. Preference tests use production adapter with a SharedPreferences contract fake and fresh connections/all30selections, plus corrupt/legacy/bounds/fallback/lifecycle cases. Actual Android process restart and hardware intensity/duration feel not executed here. Source/compilation/signature/package/API26-target35/VIBRATE/resources/DEX/ZIP checks pass. APK SHA256 045d429f0b04a0eda45838580bb98d51e36e4ad7133b29c96cdf7fd67f5ad389.

**Scope:**5existing Android files (backend/view/settings/resources/version),4new settings/preferences/test files, docs/evidence and prepended continuity records. Adaptive mapper, engine, touch dispatcher, neutral detector, queue, steering/gyro/calibration, PC/network/protocol/safety thresholds unchanged. onTouchEvent/inputPulse/native send/policy-read bodies byte-identical. No new dependencies or permissions. Opening settings retains the established safe pause; its connection remains established.

**Cache:** previous /root shared cache was absent this turn; pinned tools/dependencies restored once. Selected cache now lives in the conversation workspace build-tools/android-cache; paths recorded in build-tools/drivebench-android-cache.json. Export DRIVEBENCH_ANDROID_CACHE from that manifest, inspect/reuse resources and try --offline first. Qualified final build downloaded nothing. Source includes existing tools/android-cache launcher; SDK/cache binaries and private key excluded. Runtime retention remains best effort.

**Next phone acceptance:** install0.3.14 overPreview, keepPC0.3.10; check supported choices, previews, OFF behavior and app-restart persistence. Check15msLight matches accepted notch and requested intensity/duration differences feel useful. KeepInteractiveOFF if preferred. No network/Host changes claimed. No agents unless explicitly asked.

---

# Current record42 — vibration regression compatibility repair (5 November 2026)

**User evidence:**0.3.11 vib worked when Interactive hapticsON;0.3.12 is silent with itON orOFF. This supersedes record41's physical-pending expectation. The media-category change is the leading suspect, not a proven device-policy cause. Old backend also hid runtime errors and permanently disabled the motor after one request exception.

**Candidate:** AndroidPreview **0.3.13/code16**, PC Receiver/Host/Core **0.3.10** unchanged. Read HAPTIC_REPAIR_0313.md and HAPTIC_REPAIR_0313_BUILD_VERIFICATION.md. Preserve0.3.11 as user-confirmed positive reference;0.3.12 physical acceptance failed. Install over Preview; own switch/pairing/calibration retained.

**Repair:** automatic known touch category when touch feedback enabled/nonzero; API33+ physical-emulation detent category when touchOFF, replacing unconditional media routing. Older SDKs keep legacy game fallback when touchOFF. One selected request, no blind fallback/double pulse. No alarm/notification/accessibility usage, privileged bypass or settings write. Master/hardware/ROM policy still governs actual playback. The independent branch is a candidate until phone confirmation.

**Diagnostics:** Settings has Test pedal vibration + selectable status, no PC connection needed. Shows motor availability, route, queued/API-return counts, bounded exception types and cached numeric vibration settings. API-return is not motor acknowledgement. Errors no longer permanently disable an initialized motor; next request retries. Motor setup can retry on test/focus. Settings reads occur at setup/focus/test on worker, never per gesture pulse. Manual tests are bounded and cancelled on disable/background/dialog dismissal. Existing gesture detector/queue/timing/controls remain unchanged.

**Verified:**144JVMtests/17suites pass,0failures/errors/skips;135existing+9route/dispatch cases. Gradletest/lint/assemble pass; lint0errors/15existingwarnings; Preview v2signer/API26-target35/ZIP/Test resources/classes verified. APK SHA256 9890f2fc909c7ab7a1194ff8e592a5978ed0539de9b272a5cce239d69a908a3a. Final offline build55.9s from retained sharedcache, no tool downloads. Native Android/phone/ViGEm/LFS execution not performed. Do not assert exact ROM rejection reason or hardware success from unit tests/API return alone.

**Scope:** local haptic backend/policy/test status/UI and Android version. Actual mapper, ControlEngine, TouchInputDispatcher, HapticPulseQueue, neutral detector, steering/gyro, calibration, source publication/network/PC/protocol/safety thresholds unchanged.15ms/1dp/60ms/40ms and200ms connectionhold/50ms touch freshness retained. No dependency/permission changes.

**Next:** Test pulse first with InteractiveON (System touch), thenOFF (Physical detent on Android15); check actual notch. If silent, copy status rather than another PC/network capture. KeepPC0.3.10. Shared cache ~/.cache/drivebench-android and reusable scripts retained; --offline first, no routine redownload. Prior exports/restore and private key remain separate. No agents unless asked.

---

# Current record41 — independent game vibration (5 November 2026)

**User evidence/request:**0.3.11 vibration works as expected, but requires phone Interactive haptics ON. User wants it OFF to keep keyboard/navigation quiet, and explicitly approved independent DriveBench game vibration plus one app switch.

**Qualified candidate:** Android Preview **0.3.12/code15**, PC Receiver/Host/Core **0.3.10** retained. Read GAME_VIBRATION_0312.md and GAME_VIBRATION_0312_BUILD_VERIFICATION.md. Install over Preview; pairing/calibration preserved. Prior0.3.11/0.3.10/0.3.9 exports and0.3.8restore remain unchanged.

**Behavior:** removed the explicit HAPTIC_FEEDBACK_ENABLED gate and changed the foreground notch to API33+USAGE_MEDIA / API26–32AudioAttributes.USAGE_GAME. No system setting is written; no alarm/notification or privileged bypass flag/permission is used. Android master/media vibration, foreground/battery and ROM policy remain authoritative. Interactive-OFF operation on the user's crDroid phone is still a physical acceptance check, not claimed executed here.

**Own setting:** Settings → Pedal vibration defaultsON, stored immediately in existing private controls preferences under pedal_vibration_enabled. Disabling silently invalidates queued work; reenabling does not pulse until a new eligible edge. The generic View touch-feedback flag is no longer a notch gate. Keyboard/navigation and existing finger-down feedback remain controlled by Android. Existing15ms/48amplitude,1dp rearm/60ms cooldown,40ms stale drop, dedicated worker and lift/cancel behavior are unchanged.

**Scope:** haptic output category/gate, own observer enabled flag, view property and settings binding/resources, Android version,4focused tests. Actual mapper/ControlEngine/TouchInputDispatcher/HapticPulseQueue/edge-detector body, steering/gyro/calibration/publication/network/PC/thresholds unchanged. No runtime dependency or permission added. Existing core-ktx is used for the new preference write; no dependency declaration change.

**Verified:**135JVMtests/16suites pass,0failures/errors/skips; Gradletest/lint/assemble successful; lint0errors/15existingwarnings; Preview v2signer/package/API26-target35/ZIP/preference/resources verified. APK SHA256 c1013fc3b5ed895a78d507a2d3778cc5686ebe485ea86894a3f61655924c5fdc. Phone/Android motor policy execution remains pending; test Interactive haptics OFF with DriveBench Pedal vibration ON, then app switchOFF.

**Cache:** previous per-workspace cache was absent after runtime reset; pinned tools/dependencies restored once. Shared cache is now ~/.cache/drivebench-android, with workspace build-tools/drivebench-android-cache.json recording paths. Reusable tools/android-cache/ bootstrap/prefetch/relay/build scripts are included in source. Setup explicitly reuses all4installed components; actual source launcher passed --offline qualification in11.9s. Future agents: inspect caches before downloads, preserve GRADLE_USER_HOME, run --offline first and reuse pinned resources. Retention is best effort; private signing key and SDK/cache binaries excluded from exports.

**Next:** user phone check; keepPC0.3.10. Same source/handoff identities updated; no repository push or agents requested. Known WiFi/Host problems remain outside scope. No agents unless explicitly asked.

---

# Current record40 — local neutral-crossing haptics (5 November 2026)

**User request:** add a subtle tactile notch only on active throttle/brake entering the neutral crossover, repeatable during one contact, no pulses on leaving neutral/lift/cancel, no control-value changes or settings UI. Reuse Android development caches whenever possible.

**Qualified candidate:** Android Preview **0.3.11/code14**, existing Windows Receiver/Host/Core **0.3.10** retained. Read NEUTRAL_HAPTICS_0311.md and NEUTRAL_HAPTICS_0311_BUILD_VERIFICATION.md. New normal VIBRATE permission; no runtime prompt. Install over Preview; existing pairing/calibration retained. Older0.3.10/0.3.9 exports and0.3.8 restore point remain unchanged.

**Behavior:** pure read-only observer of current controls and the existing ±2dp band. Active pedal → neutral pulses once; neutral → pedal does not. Whole-band fast samples infer one crossing. Haptic-only1dp rearm and60ms cooldown suppress jitter; suppressed edges are consumed, never delayed. Holding neutral, ordinary UP/CANCEL/OUTSIDE, new contacts, rendering and stale events cannot generate a notch. Returning down to coast outside the crossover is silent. Existing DOWN feedback retained.

**Output isolation:** requested15ms/48-of255 pulse when amplitude control exists; Android default amplitude otherwise. Dedicated DriveBenchHaptics worker owns service/capability/settings queries and all vibration/cancel IPC. One coalesced pending pulse,40ms age limit, generation invalidation and pre-IPC recheck. No joins/sleeps/hardware call on control/gesture/render paths. No motor, disabled system touch feedback, blocked or throwing hardware produces silence. Actual motor feel/duration is hardware-dependent and needs a phone trial.

**Scope:** new observer/worker/queue and focused tests; ControllerView observes fresh positions after normal calculations and synchronizes silent resets. MainActivity adds only haptic-cancel calls at Center/connection menu/Settings/background. AdaptivePedalMapper only changes constant visibility private→internal, with identical value/calculation text. ControlEngine, TouchInputDispatcher, steering/gyro, calibration, input publication, networking/PC/protocol and every safety threshold remain unchanged (200ms hold,50ms position guard). No settings screen or dependency added.

**Verification:**131AndroidJVMtests/15suites pass,0failures/errors/skips; existing104 plus27new tests. Gradletest/lint/assemble successful; lint0errors/15unchangedwarnings; same Preview v2signer/manifest/ZIP/newDEX classes verified. APK SHA256 912eb9628a977e23bf2d14285c71a13df6c0fe34c4c2e02271b1aa488f06a50f. New tests cover specified repeated edges, jitter/cooldown, overshoots, lifecycle/ID reuse, read-only output, stale/cancelled work, failed/blocked hardware, coalescing and post failure. Real phone/Android framework vibration and LFS execution were not performed here. Known network/Host issues remain separate.

**Development cache — user requirement:** before any setup/download, inspect the active workspace's build-tools/drivebench-android-cache.json and reuse its verified SDK35/build-tools35.0.0/JDK17.0.17/Gradle8.11.1/Gradle/Maven caches. Preserve GRADLE_USER_HOME; try --offline first. This final check used the existing cache with zero tool/dependency downloads and finished in25.1s (Gradle24s). Do not rerun tool downloads/extraction on routine code changes. Cache retention depends on the runtime; durable source/signing material is separate. Paths and versions are in verification/neutral-haptics-0.3.11/cache-use.json. No private key or tool cache is bundled in source exports.

**Next:** phone test the notch repeatedly, neutral hold/jitter and lift/cancel; adjust strength later only from physical feedback. Keep PC0.3.10. Same project source/handoff identities updated, new0.3.11 APK/full source export. No agents unless explicitly asked.

---

# Current record39 — multitouch and gesture hardening (5 November 2026)

**User evidence:** the user tested Android0.3.9 and reported being happy with it. No quantified trace or new specific fault was supplied. They requested conditional, narrowly scoped hardening for simultaneous thumbs, stable pointer IDs, lifecycle correctness and neutral jitter. The review gaps below are identified from code, not attributed to their test run.

**Candidate:** Android Preview **0.3.10/code13**, existing Windows Receiver/Host/Core **0.3.10** retained. Read TOUCH_HARDENING_0310.md and TOUCH_HARDENING_0310_BUILD_VERIFICATION.md first. Preserve the positive0.3.9 working reference and its separate source export. Earlier0.3.8 restore point also stays unchanged.

**Already correct:** stable Android IDs, role acquisition only on DOWN, fixed initial anchors, simultaneous steering/pedals, ignored extra-finger non-takeover, render/input separation, bounded/exclusive pedal values, engine Stop/cancel/manual generation and recovery semantics. No ControlEngine, MainActivity, input publication, networking, receiver, protocol or safety threshold change.

**Necessary changes:** ControllerView delegates its real MotionEvent ID/index/dp frame to a small JVM-testable TouchInputDispatcher. Fresh POINTER_DOWN/POINTER_UP frames update the surviving owners' current positions; no dependence on array order. UP always releases the changed owner; final UP purges orphans. A new root DOWN clears stale ownership before admission, including rejected stale DOWN; additional POINTER_DOWN does not clear others. CANCEL/OUTSIDE preserve existing Stop callbacks. Stale positions never overwrite survivors, while releases are unconditional. The existing50ms delayed-position guard remains. No movement or ignored extra finger can acquire a role.

**Stability:** stateless spatial neutral band ±2dp about the existing crossover, no timed filter, latch, dwell, ramp or held output. Defaults: throttle fade8–33dp inward, bothzero33–37dp, brake beyond37dp/full120dp. Full travel, upward5dp deadzone, curve, calibration preferences and fixed origin retained. Fast full transitions still apply in the same event; there is no mandatory transmitted-neutral frame. Independent Lab B math called at the separated edges generates756reference cases. Boundary feedback/haptics remain a separate task.

**Verification:**104AndroidJVMtests/12suites passed,0failures/errors/skips. Gradletest/lint/assemble BUILD SUCCESSFUL; lint0errors/15unchangedwarnings; Preview signer/manifest/ZIP/DEX checks pass.572baselinefiles unchanged. APK SHA256 30cbf35b1ac778d7e494d12fc35f129923e9d2b7f84cee645ade930889ba5880. Detailed results in the completed build report. Real phone dispatch/layout and LFS acceptance of this hardening revision remain pending. Known PC-hotspot jitter and separate Host watchdog issue remain outside scope; the200ms source hold and all connection rules are unchanged.

**Persistence:** updated source/handoff identities, new Android0.3.10 APK and versioned full source ZIP. Signing key remains separate and excluded; no new dependency or repository push. Existing0.3.9 APK/source and0.3.8 restore point preserved. Keep PC0.3.10; only Android is updated. No agents unless the user explicitly asks.

---

# Current implementation — record38: Adaptive 2D touch pedals

The user approved implementing the previously analyzed Pedal Lab B integration. Android Preview **0.3.9 / code12** adds continuous throttle ↔ brake on the combined TOUCH pad. Receiver/Host/Core **0.3.10**, capability4 and the **200 ms source hold** are unchanged. Read ADAPTIVE_039.md and ADAPTIVE_039_BUILD_VERIFICATION.md first. The earlier physical assessment (record37) below remains authoritative for networking.

**Gesture:** fixed initial DOWN anchor, original pointer ownership; upward throttle, inward fade/crossover into brake, outward return to throttle at the current height with no lift/recenter latch. Pure stateless Lab B geometry, bounded exclusive analog values. Separate touch preferences default to travel120dp/crossover35dp/curve1.0; legacy steering/gyro travel remains untouched. No added ramp or boundary haptics in this step; existing DOWN haptic retained. Removing the combined TOUCH latch is intentional; the GYRO throttle-neutral interlock is preserved.

**Scope:** new AdaptivePedalMapper/settings; ControlEngine TOUCH mapping; MainActivity calibration/instructions; ControllerView guidance/contact color; InputPublication neutral-indicator accessor; app version and tests. Pointer event handler, input pulse, GYRO output body, Android transport/session/freshness, every PC source/test component and wire protocol remain unchanged. Stop, UP/CANCEL, focus/background, stale input and actual source expiry still release according to the existing policy. Keep the current Windows installation; only the Android APK changes.

**Validation:**84AndroidJVMtests/11suites pass,0failures/errors/skips; Gradletest/lint/assemble BUILD SUCCESSFUL; lint0errors/15existingwarnings; Preview v2signer/manifest/ZIP/DEX checks pass. APK SHA256 9c1010aaf4aa9a8e21f8b675d8802ad25a19d3bda557724bb5d9b43b1c12ee94. See the completed build report and raw evidence.  Independent unmodified Lab B reference produces540vectors across4calibrations. New coverage includes repeated continuous sweeps with the same IDs/anchors, steering independence, release/cancel/manual arm behavior, nonfinite/boundary/bounds checks and brake-to-throttle during recovery. No phone/ViGEm/LFS physical execution occurred here; physical gesture feel is pending.

**Acceptance:** install the new APK over Preview, TOUCH mode, Resume once, hold steering and repeatedly sweep throttle → brake → throttle without lifting the pedal thumb. Outward return with the thumb still high intentionally restores that throttle immediately. Tune separate pedal settings if needed. Lab logical pixels map to Android dp; physical size is not proven identical. Use the second-phone hotspot that previously played smoothly to isolate this gesture change. Do not claim the PC-hosted hotspot disturbance or separate Host progress fault is fixed.

**Checkpoint:** new versioned full source export plus updated existing source/handoff identities. The user's DriveBench-RestorePoint-2026-11-04-Android-0.3.8-PC-0.3.10.zip is preserved unchanged. Source exports omit caches, generated binaries, local SDK config and private signing material. Signing key remains separate. Android downgrade to code11 may require uninstalling Preview, losing pairing/settings. No repository push was requested or performed. No agents unless user explicitly asks.

---

# Current physical assessment — record37

4November2026, Africa/Casablanca. Android0.3.8 + Receiver0.3.10,200ms source hold. USER reports PC-hostedMobileHotspot still releases/recoveries but current-thumb positions persist without renewed finger-down; second-phone-hotspot configuration delivers smooth Monect-like play. PC counters first86/86 vssecond4/4. Phone90 is cumulative86+4, not90second-run faults. First bounded history15complete pairs173.467–298.191ms (median267.010); second4pairs44.733–66.137ms (median58.285). These are admission-state intervals, not measured radio/game-output durations. Lastfirstcluster11pairs/6.725846s. Emptytouch-clear histories onboth phones support improved continuity, not proof of prior cause. Neither physical duration nor count comparison is controlled.

Read DriveBench_0310_two_hotspot_findings_2026-11-04.md and verification/receiver-0.3.10/two-hotspots-2026-11-04/. Both rawPC logs preserved unchanged, all69lines reviewed; comparisonJSON and distilledAndroidreports included. NativePCstreaming request unavailable forPChotspot mapping but error0/effectiveTrue inclientmode. Topology/adapterrole/nativepolicy allchange, so no isolateddriver/radio/request-causality claim. Secondrun15scancompletions~60s apart do not consistently alignwith4recoveries; no scanstart/airtime evidence. Queue max33.899/39.187ms andoverflow0 do notidentifybefore-socket delay orjustifypriorityrewrite.

FirstTLS EOFcauseunknown; menuStop recorded; do not call86timeouts86physicaldisconnects. Secondworkererror15.702593s afterlastmenuStop witharmedFalse is distinctfromearlierdrivingjitter; sourceemitsitonlyforstoredexception, so do notdismissasprovennormalshutdown. Exactexception/code/shutdownstage isnotexported. No earlierHost150msprogresskillseeninretainedtails; unresolved, notprovenfixed. FinalWifiLockreleased/ENGINE_PAUSED/WINDOW_FOCUS areposteventstates; secondfinal132msmaximumbelongs laterarm andmustnoteraseearlier238msfrozengap.

Decision: keep currentapp pair/200ms asbaseline; practical successobservedwithsecondAP, PC-hotspot acceptance stillfails. NextengineeringfocusPChotspotrole/support and bounded sanitizedTLS/UDPexception/shutdown diagnostics, notanotherholdincrease/500msneutralgate/Ethernet/genericcapture/duplicateWifiLock. No productioncode, newbuild, dependency, deadline orWiFisetting change inrecord37. Earlier239checks remain record36 buildfacts; thisrecordaddsphysicalevidence. Noagentsunlessuserasks.

---

# DriveBench current handoff — record36

**Date:**4November2026, Africa/Casablanca. **State:** implementation and build qualification complete; physical acceptance pending.

Last user-installed Android0.3.7/Receiver0.3.9 failed physical acceptance with119recovery cycles and a separate Host progress failure. The user explicitly approved coordinated200ms holding and preservation of live touches, superseding the500msneutral qualification proposal and older100ms-only restrictions. Candidate **AndroidPreview0.3.8/code11 + Receiver/Host/Core0.3.10**, capability4/sourceHoldUs200000, is built and verified. Read HOLD_0310.md and HOLD_0310_BUILD_VERIFICATION.md.

**Verified:**146network,72AndroidJVM and21Core checks pass (239total); Gradletest/lint/assemble succeed, lint0errors/15warnings. Preview v2signer matches existing identity. Both Windowspublishes and locked restores pass. PackagedCore/Transport match tested DLLs; Host is rebuilt for200ms. Full runtime file set retained. Detailed logs/XML/diffs/hashes are under verification/hold-0.3.10/. No native Windows/ViGEm/LFS or phone touch/layout execution occurred here; do not claim physical success.

**Behavior:** last accepted full controls remain active until original conservative source+200ms; fresh input before expiry replaces them in the same epoch without neutral/rearm. Receiver/bridge/independentCore agree.40mspacket/50msproducer-sensor/100msneutral-proof/150msHostprogress limits remain distinct. No heartbeat, timer source renewal, stale/duplicate/auth-invalid renewal, extrapolation or500msqualification. Actual expiry still neutralizes; existing fresh post-challenge recovery and continuous1s recovery timeout remain. Explicit Stop, disconnect, focus/background, actual cancellation and hard faults release.

**Touch:** explicit engine session binding preserves pointers/origins/current controls during recovery; redundant unpause is idempotent; layout resizing no longer erases contacts. Real UP/CANCEL/Stop stays authoritative. Bounded8contact-clear diagnostics appear in connection details. The resize reset is a found mechanism, not proof of the user's exact prior reset cause. Tests exercise same held contacts across20recoveries, finger-up during recovery, and late-grant Stop races.

**Downloads:** drivebench-android-preview-0.3.8.apk SHA256 75a5942041de13aa740dcaa46422412e97c3d67f5e475ce22dff0a47c7841cd0; drivebench-wifi-windows-x64-0.3.10.zip SHA256 895310f044c6b431e28b2f49adf286a37c048a3cb493e5475464c35f515e89b8. Use both together and the entire new Windows folder; an old100msHost/Core must not be retained. Install APK over Preview, close old receiver, extract new folder, pair with new QR and Resume once. Next: ordinaryWiFi/LFS physical comparison, checking whether brief disturbances preserve held controls without lifting fingers; retain existing automatic PC timing report and Android connection details if a fault recurs. No new Ethernet/generic capture loop or duplicateWifiLock.

**Known limits:** >200ms usable-source outages can still dip; the separate150msHost-progress kill and periodic delivery disturbance remain unresolved. Newhold does not prove a disconnect after200ms. Do not quietly widen the watchdog or admission freshness gates. Same handoff/source Library identities retained; private Preview keystore stays separate and excluded. No agents unless user asks.

---

# DriveBench — project handoff and test record

**Checkpoint date:**4November2026, Africa/Casablanca.  
**Record revision:**35.  
**Current physical result — record35:** USER tested Android0.3.7 + Receiver0.3.9. Acceptance FAILED: throttle/steering pulse between neutral and held controls.119suspensions/119completed recoveries on BOTH sides; retained14pairs in4.401205s, median77.864ms neutral-state interval. The first-fresh-packet policy is too eager during sustained jitter; build tests did not cover unacceptable chatter. Read DriveBench_039_physical_run_findings_2026-11-04.md and verification/receiver-0.3.9/native-first-run/.
**Additional confirmed failures:** Native WiFi request unavailable for this hotspot's connected-radio mapping, so our request was not applied. Host150mscompletion-progress supervisor fired with input16msold and producer3msfresh; Host killed its child process. Driver hang vs local status/scheduling delay is unisolated. Later TLS EOF does NOT prove WiFi disconnect or direct causation by child termination; Serve termination reason currently suppressed. Faultqueue27.839ms, laterheader96.191ms: do not conflate.
**Next engineering decision:** Neutral qualification/stability gate before re-energizing (500ms candidate, validate on this burst pattern); separate genuine qualifying-source progress from completed recovery; retain100msoutput cutoff and a bound on continuous absence of usable source. Instrument local Host completion/read/supervisor stages and sanitized TLS termination reason before guessing at watchdog changes. This revises prior first-fresh-packet behavior to prevent chatter. No new code/build/cutoff/Host-watchdog change in record35. No Ethernet/heartbeat/cached timestamps/generic capture loop/duplicate WifiLock. Original0.3.9build checks below remain build-host facts, NOT physical acceptance.

**Record34 below is historical build qualification; its pending-acceptance wording is superseded by record35:**
**Current applications:** Last user-installed AndroidPreview0.3.6 + Receiver0.3.8 still paused. Approved correction candidate **AndroidPreview0.3.7/code10 + PC Receiver0.3.9** is now built and verified. Update BOTH together; physical acceptance is pending.  
**Record34 implementation and authorization:** User strongly approved the record33 plan. Delayed return feedback is diagnostic while actual foreground producer/sensor input stays fresh. Successful authenticated post-challenge admission with Host neutral readiness ends that neutral recovery episode. A monotonic successful recovery count in TLS ACKs proves progress across missed intermediate grants; epoch/status/neutral/Suspend/cached frames never renew an episode. One second of continuous unusable input still latches. Stop/focus/background/cancel/clock/driver rules remain. The100ms active source/output cutoff,40ms packet,50ms producer/sensor and150ms independent Host-progress limits stay. Native Windows streaming request runs off UI/packet workers on only the selected IP interface's directly matched or explicitly lower-stack mapped unique connected radio. A reported connected-state scan fallback is attempted if streaming is unsupported. Disconnect/close releases this client's votes; passive ACM history is bounded32events. Unsupported/ambiguous hotspot mappings are unchanged; driver/radio benefit is unverified.  
**Record34 verification:**136network/native request lifecycle checks,67AndroidJVM tests,21Core checks pass. Android build/lint0errors/15warnings; APK v2 signature matches installedPreview identity. Windows self-contained publish succeeds; tested Transport matches package; original working Host/Core and runtime/backend payloads retained. Read RECOVERY_039.md and RECOVERY_039_BUILD_VERIFICATION.md; detailed logs/XML/identity/package manifests and source diffs are in verification/recovery-0.3.9/. Native Windows WLAN/ViGEm/game execution was not possible on this Linux build host. No GitHub repo/commit/Actions claim.  
**Immediate next action:** Close old receiver; extract the complete new Windows ZIP into a new folder; install the APK over Preview; pair and tap Resume once; drive normally over Wi-Fi. No new generic capture utility, Ethernet/hardware questionnaire or active-cutoff increase. Preserve0.3.6/0.3.8 as baseline. Actual pauses/neutral dips and native API effective state must be assessed in the user's physical run.  
**New artifact filenames:** `drivebench-android-preview-0.3.7.apk`, `drivebench-wifi-windows-x64-0.3.9.zip`, `RECOVERY_039_BUILD_VERIFICATION.md`. Resolve by exact filename when their current Library IDs are needed. APK SHA256 `20301eed4fa67c397683d024330ddb5285b050ce7db0aacbaf878085f24b8286`; Windows ZIP SHA256 `a55aed03b89ea756012033231aab1447e567e25ab4aa2470adf036dd986ae44c`. Source and handoff retain their existing Library identities.  

**Record33 baseline below (historical plan wording is superseded by record34):**
**Current applications:** User-confirmed Android Preview0.3.6/code9 + Receiver0.3.8 STILL PAUSE. This run recorded four network-policy manual latches at approximately60s intervals and a separate real focus-loss Stop. Read DriveBench_038_run_findings_2026-11-02.md and verification/receiver-0.3.8/followup-2026-11-02/. No new production app/build was made in record33; the100ms active cutoff is unchanged.  
**Immediate next action:** Correct reverse-feedback-triggered suspension and recovery eligibility across completed genuine source progress, then test a session-scoped supported Windows Native WiFi streaming/scan request on the correct radio, accounting for MobileHotspot/WiFiDirect connected-state limitations. Do not blindly raise the neutral recovery window again. User is considering increasing100ms, not yet authorizing a specific held-command policy. An optional200–250ms mode is a later explicit product tradeoff, coordinated acrossReceiver/Host/Core, if needed. No Ethernet/hardware questionnaire, fake traffic, repeated generic capture utility or newduplicateAndroidWifiLock.  
**Record33 evidence and limits:** Uploaded current PC log libfile_c910399bebd48191adca5c801f5a2962:16suspensions/13genuine PC recoveries;phone observed7. Four clusters start60.074893/59.911189/59.909721s apart, with5/2/4/2grants then manual latch around1.0–1.1s afterfirstloggedtransition. Maxqueue28.115ms/work8.008ms/overflow0 do not show150–500msdownstreamadmissionstall; before-socket/radio cause unisolated withoutmatchedNICtrace. Deterministic witnessesagainstunchanged0.3.8source PASS:authenticatedSuspendoverrides94.995msremaininglease; fivegenuinegrantsstillhardlatchattheold1sepisodeboundarywith94.440mscurrentleaseleft. Androidfeedback>150ms can itselfrequestSuspendwhileproducerfresh; largeroutputcutoffalonecannotpreventthis. These policymechanismsareverified, notexactpacketreplay. Near60spatternconsistentwithMicrosoftdocumentedscanlatencybutnotproven. Proposedfixesandprimarysourcesindetailedfindings; noimplementationclaim. Existingprodbytesanddependencylockfilespreserved.  
**Record32 status:** Historical candidate below has now received physical testing and does not meet acceptance.  
**Record32 result and correction:** Uploaded PC log libfile_e1855befad788191ade74d19feb461a6 plus pasted Android report/screenshot IDs libfile_520b3309d4bc81918719121bea73b7a5 and libfile_68de0e81eb3c8191ab49b5a570e22588. Five auto-latches~60s apart plus deliberate menu stop. Four phone recoveries are real; PCcounter0afterclose was a diagnostic defect. Measuredqueue0.772ms/work8.010ms/overflow0 do not identify upstream cause. FreshUI-at-event3–15ms; latestWINDOW_FOCUS is menu/report state. Reproduced old300ms-vs500ms-policy cluster failure, now corrected with1000ms eligibility/500ms reset, capability2+exact parameter negotiation, coalesced event-driven control notifications, lifetime counters and32bounded transition records. No active-lease widening, heartbeat or cached-source renewal.111network/64Android/21Corechecks pass; Androidlint0errors/15warnings; originalHost/Corebinaries retained, testedTransportidentity/CRC/signature checks pass. Physicalcandidatevalidation remains pending. The earlier record31 implementation below is historical where its300ms window/capability1 differ.
**Policy authority:** The latest user explicitly approved automatic recovery and input/render separation, retaining100ms neutralization and requiring genuine fresh authenticated input without heartbeat, cached timestamp renewal or UI stops. This supersedes earlier manual-Resume-after-every-transient-expiry instructions in historical records. The first qualifying post-challenge packet can recover immediately; the older proposal's extra two-snapshot delay is superseded by the latest instruction.

**Record31 implementation:** Receiver Admission now retains bounded original drive intent through recoverable source/input/feedback interruptions. Network epoch is the authenticated recovery challenge; producer must observe it before publishing a new snapshot. Original auth/session/sequence/40ms packet/50ms input-sensor/conservative clock/source100ms checks stay. Independent Host InputLease and Core/Host source/binaries unchanged; typed source-expiry callbacks cannot cancel a newer accepted deadline, hard Host failures stay separate, and active publish waits for current Host epoch readiness. Recovery300ms first-interruption window, no neutral/status renewal,500ms healthy hysteresis. Stop wins epoch/late-grant/prepared-send races. Status remains real-input-driven/paced; rejected neutral feedback cannot establish neutral proof. New capability rejects mismatched peers. Android control engine stays on real input-dispatch owner with16ms Handler publication independent of VSYNC; rendering uses detached immutable snapshots on a30Hz SurfaceView thread, readout10Hz, actual sensor samples and conservative MotionEvent time conversion. No new heartbeat, fake traffic, retransmissions, artificial source freshness, send-rate increase or deadline widening. Explicit cancellation clears contacts; brief recovery preserves actual live contacts and finger-up is respected. Build-host102network/61Android/21Core checks pass; lint0errors/15warnings; matchedAPKsignature/Windowsmanifest/CRC/testedTransportidentity checked. See actual build/check/digest record; physical acceptance pending. No GitHub repository/commit/Actions created.


**Latest record23 — companion0.1.3:** User photographs show0.1.2 failed before capture because native filter list contains sole row1 DriveBench_10596_check_e... UDP49173. Long generated check names were truncated by pktmon, defeating exact ownership confirmation and cleanup; subsequent attempts refused the leftover. Our companion defect, not user setup. Both new names19characters, long names rejected before native commands. Exact photographed legacy row recovery only: no activePktMon trace, same list rechecked immediately before removal, empty verified afterwards. Arbitrary/extra/changed/unknown filters preserved. Native commands not atomic; do not concurrently configure Packet Monitor.37compiled checks pass; Windows x64 publish/package verified. Applications remain byte-identical. No new pause timing captured, no pause fix claimed.0.1.2instructions below are historical and superseded by CAPTURE_013.md.

**Record24 native result:** Usable uploaded DriveBench-capture-20261101-193217-8172.zip (libfile_4c7dd47c84948191ac92778fc433694c).82.121s packetspan,4778consecutiveinputs/no missing seq/no duplicates,1464feedback/20seqholes not lossproof. Armed input gap140.980ms vs17.086ms phone schedule then8packetswithin2.290ms supports upstream delay/bunching; does not isolate firmware/radio/driver. Another feedbackgap160.096ms also160.076ms inPCsendtimestamps with nearbyinputgap45.38ms, so no radio-only conclusion. Original mixed pausecauses uncorrelated. Currentcapture directions10.73.217.136phone/.201PC. Preserve source/key/lease rules. Earlier pending0.1.3run instructions below are superseded.

**Record25:** Separate-run evidence stored in SEPARATE_ANDROID_RUN.md. Epochreject mayfollow expiry; diagnostic lastreject persists acrossacceptedinputs. First event recentfeedback6ms carried100ms echo; secondlastgood5ms echo doesnotmeasurelatergap. Later WINDOW_FOCUS notinitiatingproof. Currentphysicalrootcause unresolved; powerplanexperiment pending, notapplied.

**Record26:** New same-run uploadedZIP libfile_974a1d4018048191b15d79afb1ad1181.433pilot/31583main,24123consecutiveinputs3746..27868,7460feedback;413.399s actualpacketspan.12matchedphoneevents withinlast154s.1078070604feedback165ms maps148.667msNICgap/burst;1078098261UDP108mapscontinuousNICinput/max23.614ms and150.134msPCsendgap. Bothupstreamdelay andPCreceivepathdelay supported; mechanismstillunisolated. LatestreleasedWifiLock/ENGINE_PAUSED isposteventstate, notcauseproof. Powerplanexperimentreportednofix, exactsettingvaluesnotgiven. Noapplicationchanges. Readnewreport; oldNEXTinstructionsarehistorical.

**Record27 implementation:** User explicitly approved dedicatedreceiveworker plan. Receiver0.3.6 uses synchronoussocketread on dedicatedAboveNormal-requestthread andseparatenormalprioritydedicatedadmissionthread.16slotpreallocatedSPSCbuffer; noapplicationgate/auth/output/diskwork iningress. Onfull dropnew/countoverflow; noqueuewait/unboundedgrowth. Alloriginalsample/clock/auth/epoch/deadline/Resume policy remains. Bounded16stop/faultsnapshots plusqueue/gate/auth/admission/outputworkmaxima, stageage andsocketage exported offworkerthreads toDesktopDriveBench-receiver-timing.log. TLS/UDPStop captured aswellaswatchdogexpiry.76network/21Core checks pass, finalWindows publish/testedTransportidentity/ZIPCRC/digests pass.425files/63,594,384bytes/SHA256683c501286c011d900690af0692f1e76117c27f828ef0b9c856856009c63a3be. Android/Core/Host/Wire sourceunchanged; originalHost/Corebinary retained. No physicalWindowsUI/driver/game test; optionalLinuxnative-pipetestnotqualified (PermissionDenied/missingportableHost), productionduplexstreambridgechecks passed. Incoming149msbursts remain separate; no guaranteephysicalpausesfixed. Prior keep0.3.5instructions below historical.

**Record28 physicalreport:** PC0.3.6confirmed,8163reads/overflow0,10matchedphone/Desktopsnapshots. Maxqueue9.453/work6.767/gate0.450/auth2.136/admission1.698/output1.812ms. No100msdownstreamstallseen; notprovenpriorcausefixed. ReaderreturndelaysunmeasureduntilNICcomparison. Fouridleemptybufferreadages86.34/72.429/80.115/90.052ms. FinalworkersFalse/Falseconsistentwithshutdown; allfaultworkersTrue/True. GCcountsnotpauseproof. Preserveguards, priorityunchanged. Noimplementationthisrevision.

**Record29:** NewZIP libfile_1e78924dba5881919c0f2d2ad5c7a779 +Desktoplog libfile_cd04a498cc8481918459735dbf32a8e7 +phone.158logs.477pilot/4588main;3462consecutiveinputs893..4354,no>100msNICgapsyetpacketage/sourceexpiry.1928/4100NIC→read~0.243/0.242ms, dataalreadybunchedatNIC; no100msC#unreadstallatthoseevents. Otherwatchdogread~0.193msapprox. UI55eventinPILOTpacket462flags16/UI55147us; actualphoneUIpublicationstall. Lifetimequeue24.402msaroseafterfaultsnapshots(max1.664ms),donotmisattribute. No newappchange. Physicalpausesunresolved, currentreaderfastatobservednetworkfaults.

**Record30 researchedplan:** User explicitly says Ethernet is not acceptable as a requirement, demands all-evidence reflection and a plan. No newapplicationbuild. Maininference: realbefore-NICjitter andphoneUIstalls combinewithoverlylatchedfaultpolicy; ordinaryapplicationcannotguaranteeperfectWiFi. Planretains100msneutraldeadline/40mspacket/50msUI-sensor/150msHostprogressguards butPROPOSESchangingmanualResumeoneverytransientexpiry via newauthenticatedrecoverygeneration/validdriveintent/Hostneutralack.300msrecoverywindow/500mshealthyhysteresis areprototypetestcandidatesWHILENEUTRAL, not longerinputleases; numericselectionpendingtracevalidation. Atleast2genuinepostchallengecontrolcycles, Stopcancels, noheartbeat/restampingcachedinput. Androidcontrolowner/renderseparationwithrealUI/inputprogressageguard, boundedlatestvalidfullstatecoalescinghonorsStop, event-drivenstatusforactualrejectedauthenticatedinputdoesNOTrenewsource. CoordinatedAndroid/Windowsreleaseplannedafterdeterministicreplay/racetests. CiteofficialAndroidgameloops/NDKChoreographer, AOSPlowlatency/WifiLock, RFC8085 inplan. No mysticalQoS/priorityfix, no extra hardware/rootrequirement. Explicitfeasibilitylimit:150msmissinginputcannotbecontinuouslyactiveunder100mscutoff; briefneutraldipsmayremainunlessaSEPARATEhold-policychangeisapproved. OldEthernetnextstepsbelowwithdrawn.

## 1. Historical continuity (current record31 above takes precedence)

Read CAPTURE_013.md and verification/capture-0.1.3/USER_TRUNCATED_FILTER.md first; historical CAPTURE_012.md, verification/capture-0.1.2/USER_COUNTERS_WITHOUT_PACKETS.md, CAPTURE_011.md, verification/capture-0.1.1/USER_CAPTURE_FAILURE.md, verification/capture-0.1.0/USER_RECEIVER_035_REPORT.md, current source and newer user messages. Capture is observational: no packets generated, no heartbeat, no fake neutral/source renewal, no changed application thresholds or Wi-Fi/firewall settings. The user explicitly prohibits a new heartbeat. Priority3 WifiLock is already implemented in installed0.3.4, foreground+connected and released background/disconnect/destruction; held is acquisition, not verified firmware effect. Do not reimplement/duplicate it.

**Latest0.1.1native result:** uploadedDriveBench-capture-20261101-184708-2160.zip. Native start/status/counters/stop/export/cleanup all exit0, original None parser fixed. IntelDualBandWireless-AC3165Upper counterRx4300/645000bytes,Tx1319/184660bytes. Approx74.544s trace. However12,225byteETL reports3WMI metadataevents and152bytePCAPNG contains onlysection/interface/statistics blocks, no packetrecords. Native exporter confirms0packets; oldtoolResult0was therefore not usable-recording success. No new phonepausehistory attached and no gap measurement possible. Totals are not a lossratio. EventsLost0/BuffersLost0/captureDropCount0 are not networkno-lossproofs. Recording shows16MBfilelimit with16MBbuffers/128MBallocated; circularoverwriting/finalization is a plausible concern, not provenphysicalrootcause. Default0x12rawflagwaspresent; do not claimrawloggingdisabled or blameuser/WiFi.

**Companion0.1.2:** standard512MBcircularfileceiling perstage instead16MB (diskceiling, not RAMorinputlease).5secondpassive check on already-flowingUDP, stop/export/structurallyinspectPCAPNG; only then requestdriving/mainrecording. No trafficgenerated. Empty/malformed exports are errors, including whennativeexit0; rawfiles/logs preserved. Pilot/mainownershipcleanup independent. MainEnter/5minstopunchanged. ActualemptyPCAPNGhexfixturecount0, packetfixturecount1, corruption/zero-export guards plusprevioussafeguards:24compiledchecks pass. Windowspublish/manifest/runtime/packageverified;63appfiles unchanged. Native0.1.2packetretention stillpending. Companion7files/98,587bytes/SHA25678a3828ad075ab01ad8e8cc74ff61c5460c389e02200b5ba3372d684fc9d2ea2.

**Earlier0.1.0capture result:** user uploaded two0.1.0 result ZIPs and a matching screenshot. Both native logman and pktmon-filter-list commands exit0; Windows stdout is Packet Filters: followed by indented None. The companion rejected that empty-list form before adding filters/starting capture. Both ZIPs contain only command/error/info TXT files, noETL/PCAPNG. This is our parser defect, not evidence of existing filters or a new network fault. No cleanup/reset command is needed for these attempts. Exact listing retained in testdata/pktmon-empty-windows-22621.txt; old parser regression fails, corrected0.1.1 passes19compiled orchestration checks. Windows publish/runtime/manifest/package checks pass; actual native recording still pending. All63application files unchanged. New companion8files/97,952bytes/SHA2563bad7b8017a5d934b56948c7229d07625dc265e07fc08df4ffdeb4bb4f3324e4. Preserve existing/foreign-filter guards; a bareNone or unknown extra output still refuses capture. Do not tell the user to clear filters or reinstall apps.

**Previous driving evidence:** two pasted reports overlap; two unique pauses60.021seconds apart.1069606473ms: phone feedback age164ms; frozenDRIVING arm1/request1, wake17/max18ms, UI6ms/NONE, lastfeedbackgap53/max107ms, lastecho5ms/PCresidence0.1069666494ms: PCsourceexpiryUDP101/valid101/dropNone; frozenDRIVING arm2/request6, wake17/max18ms, UI3ms/NONE, feedbackage115ms, lastgap66/max71ms, lastecho3ms/PCresidence0. Both screens show WAITING with retained cause/TapResume; duration unknown, not a proven permanent deadlock. Latest WINDOW_FOCUS and later maxfeedback457/468ms are separate from frozen driving snapshots. An unfinished164ms gap can exceed previously completed107ms max; no contradiction.

**Topology clarified:** current192.168.137.1 PC /192.168.137.57 phone report; user says both PC Mobile hotspot and phone hotspot have been tried with the same issue. Do not ask the same topology question or blame an external router. These data do not uniquely isolate radio/AP/PCdriver/worker scheduling. No PacketAge/Epoch appears in this latest report, but that is not proof those never recur or a controlled improvement measurement. None does not prove zero loss. Input/status counts use different rates. Last good echo/PCresidence do not measure missing/unsent traffic.

**Capture design (unchanged in0.1.1):** native Packet Monitor via checked command arguments, no shell. Preflight refuses active PktMon logger, existing/unknown filter lists; creates one sole privateUDP49173 filter. Records NIC capture points,256byte prefixes, circular16MB, Enter/5minute stop, keepsETL/PCAPNG/stats/command log. TLS49174excluded. Cleanup removes global filters only while the private filter remains the sole row; preserves concurrent foreign filters. Failure/ownership checks retain actionable output. Capture may duplicate appearances across virtual/physicalNICs; correlate interface/sequence and capture-loss metadata. NIC timestamps are not over-air timestamps.

**Historical0.1.0 verification (superseded by0.1.1):**16compiled capture-orchestration checks pass using a fake native runner; Windows x64 publish succeeds.7file95,804byte companion ZIP; SHA2562324f75ae7e83b86ecefd95466ffd0b12d39828ae0130c11c9e8099965f9adb6.187sharedruntime files checked against existingPC0.3.5; consoleWindowsBasefacade not copied. Administrator manifest/ZIPCRC/digests verified. No nativeWindowscapture executed here. Existing applications are byte-identical to record19; old67network/21core/49Android suites not rerun. This companion is evidence collection, not a pause fix. No new APK or receiver update this revision.

**Preserve:**100ms source/Host,40ms packet age,50ms UI/sensor,150msfeedback/progress, auth/clock/epochs, explicit Resume/fresh contacts. Clock0.3.5 interval intersection remains; output recovery unchanged. Do not widen limits or auto-rearm to hide gaps. Do not repeat old driver/LFS/same-Wi-Fi tests. After capture, distinguish observed NIC input gap from later PC processing stall and outgoing feedback from later delivery/reception, subject to capture-loss checks; implement only a supported correction.

**Continuity:** same saved source/handoff identities, filename date2026-10-31 with current record22. No GitHub repo/commit/push/Actions execution exists. Scratch/toolchains may disappear. Private Preview signing key separately saved/excluded, needed only for future Android builds. Historical before-sources/reports remain evidence, not current instructions.

## 2. Product goal and constraints

Build an Android phone-as-controller app for PC driving games, improving on Monect's difficult steering-wheel touch control and awkward gyro-plus-pedal interactions. The user places high importance on this project. The intended experience is comfortable landscape driving with precise analog steering and pedals, low perceived latency, dependable release behavior and clear connection state.

| Item | Current information |
| --- | --- |
| User-reported PC OS | Windows 10, 64-bit |
| Observed diagnostic OS string | Microsoft Windows NT 10.0.22621.0; X64. Exact Windows edition/full build has not been independently verified. Do not silently replace the user's OS statement with a guess. |
| PC performance | Very low specification, described as below Core i3 equivalent; exact CPU/GPU/RAM unknown |
| Hardware-detail policy | The user explicitly authorized proceeding without exact hardware and Windows build unless an observed problem makes them necessary |
| Phone | Realme GT Neo 2, crDroid Android 15 |
| Network | Phone and PC both on Wi-Fi |
| Android development setup | User has no local Android app-building environment; 0.2.0 and the new networking 0.3.0 APK were built in the development environment and delivered. A GitHub build workflow is included for future use |
| GitHub | User has an account and installed the GitHub plugin. No project repository, push, Actions run or release has been created in this work. Repository tools became visible later; availability is not proof a repository exists. |
| First game | Live for Speed 0.7G, OLD GRAPHICS demo, now installed and showing an Xbox 360 controller |

Control directions already explored:

- **Touch steering:** broad left-thumb steering area, avoiding the tiny wheel target.
- **Touch pedals:** right-thumb upward motion for throttle, inward/left motion for brake, with a neutral band that re-arms throttle deliberately; do not unexpectedly restore an old throttle value after braking.
- **Gyro steering:** relative calibrated rotation with broad dedicated pedal zones, left-thumb brake and right-thumb throttle.
- Both layouts are implemented natively in landscape. Android/Receiver 0.3.0 adds the PC transport; physical phone/Windows behavior is not yet observed. Preserve the comfortable driving-control objective.

## 3. What exists now

| Component | State |
| --- | --- |
| Detailed architectural blueprint | Written; separate Markdown artifact, linked below |
| Windows DriveBench App / Host 0.1.0 | Built, delivered and running on the user's PC |
| Dry-run backend | Delivered and user-tested |
| Optional ViGEm Xbox backend | Delivered; user installed driver and confirmed attachment/readback |
| Startup diagnostic 0.1.1 | Built, delivered and run; identified missing/unavailable bus driver |
| InputCheck 0.1.2 | Built and delivered; live x64 DirectInput/XInput capture passed with LFS closed; comparison capture superseded after user-reported LFS recovery following reboot |
| Android app / APK | **Current Preview0.3.4 is physically paired and reports frequent pauses.** Historical49 JVM checks, lint0errors/15warnings. No new APK in revision19. |
| Wi-Fi UDP input / TLS pairing | Receiver0.3.5 is user-confirmed running; two pauses remain. No app changes in record20. Prior67network/21core checks historical. |
| NIC capture companion0.1.2 | Native0.1.1 counted traffic but exported no packet records. New recorder check/format validation,24checks; native0.1.2 retention pending. Existing apps unchanged. |
| Native sensor capture / calibration | **Implemented:** rotation-vector subscription, relative quaternion calibration, freshness reset and modest smoothing; custom-ROM behavior not yet observed on the phone |
| Game profiles and button actions | **Not implemented** |
| Supported production driver backend | **Not selected/qualified**; ViGEm is a retired prototype dependency |

The historical local exerciser has analog sliders and does not connect to a phone. The new **DriveBench.Receiver.exe** is a separate WPF app that connects to Android 0.3.0 and reuses the existing Host/ViGEm backend. Close the old exerciser before starting it. Starting the historical Dry run creates no virtual device/game input.

## 4. Confirmed test results

Evidence types are distinguished deliberately: **build-host checks** are automated checks run during development; **user-confirmed** results are observations reported from the real PC; **pending** means no successful result has been supplied.

| ID | Test | Result and evidence |
| --- | --- | --- |
| B01 | Core protocol/state checks | **Build-host pass:** 21 checks, including a 10,000-report replay/reorder trace; later rerun with the same 21 passing |
| B02 | Windows WPF App and Host compilation/publish | **Build-host pass:** Windows x64 self-contained package produced; actual Windows operation was subsequently observed by the user |
| B03 | Cross-process automated integration | **Not passed locally:** the Linux build environment blocked Unix sockets underlying named pipes. The test executable compiled; the provided Windows workflow has not been run. |
| W01 | Dry-run host start | **User-confirmed pass:** “Host submitted … Idle,” zero input |
| W02 | Hold throttle then release | **User-confirmed pass:** output rises while held, clears on release |
| W03 | Timed steering/brake test | **User-confirmed pass:** Armed during the test; sliders/output return to zero and Idle after five seconds |
| W04 | Initial ViGEm start | **Failed initially:** generic “Host exited”; original host.log contained earlier dry-run starts/neutral exits only |
| W05 | Diagnostic 0.1.1 | **User-confirmed diagnostic result:** VigemBusNotFoundException from ViGEmClient construction, exit code 1 |
| W06 | Driver installation / virtual attachment | **User-confirmed pass afterward:** following official 1.22.0 installer instructions, app reports “Virtual Xbox device attached” |
| W07 | Windows game-controller panel steering | **User-confirmed pass:** joy.cpl Test indicator moves for a +50% steering timed test and returns to center after five seconds |
| W08 | Simultaneous separate XInput pedals | **User-confirmed pass:** brake 255/255 and throttle 255/255 simultaneously; “XInput readback matches”; normal reset afterward |
| W09 | Nonzero steering during LFS troubleshooting | **User-confirmed pass:** at +100%, Host submitted steer **32767**, with **“XInput readback matches”** |
| G01 | LFS controller enumeration | **User-confirmed pass / screenshot:** “1 controller detected,” Controller (XBOX 360 For Windows), Gamepad |
| G02 | LFS raw axis movement, before PC reboot | **Historical failure:** no visible axis response to timed steering or pedal tests; see G05 for later recovery |
| G03 | Windowed-mode test | **No improvement:** LFS beside DriveBench, timed test Armed, no LFS movement |
| G04 | Refresh / restart / controller reset | **No improvement reported:** refresh, fresh LFS launch with host kept running, Force feedback no, Shift+C controller reinitialization |
| G05 | LFS input after a full PC restart | **User-reported recovery:** “Never mind. Lfs seems to read the inputs now after I restarted the pc”. Exact cause is unconfirmed. Later user messages accept the working PC/LFS baseline. |
| G06 | LFS input after recovery | **User-confirmed pass:** combined pedal-axis checks passed; user subsequently reiterated that everything works and shows in the game. Accept the working baseline and proceed. This does not establish independent simultaneous LFS pedals. |
| G07 | Former additional offline-car check | **Superseded as a development gate by user direction.** The user explicitly rejected further diagnostics and confirms input works in-game. No separate detailed driving-session report is invented. Do not ask for this check again without a new concrete fault. |
| D01 | Diagnostic 0.1.1 exception-capture self-test | **Build-host pass:** intentional managed exception printed with stack trace; does not qualify driver behavior |
| D02 | InputCheck 0.1.2 compilation and summary/ABI checks | **Build-host pass:** native structure sizes, unavailable versus failed reads, aggregated error counts, unchanged versus moving samples, separate axis ranges |
| D03 | InputCheck 0.1.2 live capture with LFS closed | **User screenshot confirms pass:** one DirectInput controller; setup/data-format/cooperative-level/acquisition all 0x00000000; 400 successful DirectInput samples; two axis-change events; X range **32767..65535**, returning to 32767; **Errors: none**. XInput slot 0 also has 400 successful samples, two axis changes and two packet changes, with LX reaching **32767**, no errors. **LFS process present: False**. |
| D04 | Same capture with LFS running/focused during the pulse | **Superseded, not run/reported:** no longer requested while LFS is receiving input after reboot. Retain as an option only if the failure recurs. |
| A01 | Android 0.2.0 APK assembly | **Build-host pass:** `assembleDebug`, AGP 8.9.2 / Kotlin 2.1.20 / Gradle 8.11.1 / JDK 17, compile/target 35, minimum 26 |
| A02 | Android control engine | **Build-host pass:** 7 JVM tests, zero failures/errors/skips; pointer ownership, pedal re-arm, stop/mode reset, gyro brake priority, finite limits, relative quaternions, stale/future sensors |
| A03 | Android lint | **Build-host pass with warnings:** 0 errors, 8 warnings; see ANDROID_BUILD_VERIFICATION.md |
| A04 | APK artifact validation | **Build-host pass:** signature verifies, ZIP CRC valid, package/version/min/target correct, no Android permissions; SHA-256 recorded below |
| A05 | Phone install, native UI and real sensors | **Not yet observed:** no physical-device/emulator run was performed in this build environment. Do not claim rendering, ergonomics or custom-ROM gyro correctness from JVM tests alone. |
| N01 | Transport 0.3.0 network checks | **Build-host pass:** 29 checks, including actual loopback TCP/TLS/UDP with an in-memory output adapter; pairing/replay/clock/expiry/EOF/reconnect/second-phone protection |
| N02 | Windows Receiver 0.3.0 and existing Host publish | **Build-host pass:** self-contained win-x64 publish; all shared runtime files match except the console WindowsBase.dll facade, which is deliberately not copied over the WPF implementation |
| N03 | Android 0.3.0 checks | **Build-host pass:** 15 JVM tests, 0 failures/errors/skips; lint 0 errors/16 warnings; APK signature, package/version/permissions and ZIP CRC verified |
| N04 | New HostConnection actual named-pipe execution | **Blocked on build host:** optional cross-process check reaches AF_UNIX socket creation denied (SocketException 13). It compiles but did not pass locally. Provided Windows workflow runs it; no remote run is claimed. Do not ask the user to redo old PC diagnostics because of this build-host restriction. |
| N05 | Physical Android 0.3.0 attempt | **User-observed failure before PC connection:** native app renders, but shows LOCAL CONTROLS and “Connect the phone to the same Wi-Fi as the PC” after scanning; user explicitly confirms same Wi-Fi. Receiver still shows pairing QR. This message comes from the default-network preflight gate, not a demonstrated firewall/driver/LFS fault. |
| N06 | Android 0.3.1 correction | **Build-host pass:** 21 JVM tests, 0 failures/errors/skips; lint 0 errors/16 warnings; signature/package/version/ZIP verified. Six regressions cover selection and connection presentation/Resume. Existing Windows receiver/protocol unchanged. |
| N07 | Physical 0.3.1 pairing/control | **User-observed failure:** screenshot 1000051199.png shows NOT CONNECTED, CONNECT FIRST, PAUSED and the generic “Connection interrupted…” message. Source places this after Wi-Fi selection; actual failed call/cause was hidden. No successful pairing or in-game phone control is established. |
| N08 | Android 0.3.2 detailed-error build | **Build-host pass:** 25 JVM checks, lint 0 errors/16 warnings, APK signature/package/CRC verified. Adds per-attempt call/error reports with redaction and bounds; no Windows, driver or wire-policy change. |
| N09 | Physical 0.3.2 error capture | **User-observed:** PC 10.240.77.201:49174; selected Wi-Fi 10.240.77.40/24; default Wi-Fi/cellular/VPN all false; TLS_CONTEXT → WIFI_BIND → FAILED WIFI_BIND; SocketException: socket failed: ECONNREFUSED (Connection refused). No TCP_CONNECT stage. |
| N10 | crDroid app network restriction | **User-observed progress after setting change:** the user followed the per-app network access instructions; WIFI_BIND now passes and default Wi-Fi becomes true. The prior socket-creation refusal is resolved in the new attempt. |
| N11 | Physical 0.3.2 TCP reachability | **User report and screenshot:** same endpoint 10.240.77.201:49174, selected Wi-Fi 10.240.77.40/24, default Wi-Fi=true/cellular=false/VPN=false; TLS_CONTEXT → WIFI_BIND → TCP_CONNECT → FAILED TCP_CONNECT; ErrnoException: isConnected failed: EHOSTUNREACH (No route to host). Screenshot 1000051202.png, Library libfile_cfbc786947ac8191a7835e1fd976eee1. No TLS handshake, pairing or input channel is established. |
| N12 | Android-to-PC pairing and in-game driving | **User-confirmed pass after setup instructions:** “It has worked now. I even drove the car inside the game.” Compatible versions Android 0.3.2 / Receiver 0.3.0. Exact Windows setting changes are not separately reported; do not claim a uniquely proven firewall cause. |
| N13 | Intermittent pause while driving | **New user-reported fault:** repeatedly/randomly PAUSED, requiring Resume. No exact bottom message, steering mode, timing, frequency, trigger or screenshot of a pause supplied yet. No new code/binary has been issued for this symptom. |
| N14 | Captured pause screen | **User screenshot:** 1000051205.png / libfile_a7e81bab0964819199038278dc6caa56 shows Android 0.3.2, Touch steering selected, PC · WI-FI, PAUSED, RESUME and only Stopped — tap Resume on the phone. No precise local pause cause is retained in that build. |
| N15 | Preview 0.3.3 verification | **Build-host pass:** assembly + 31 JVM tests (all prior 25 plus 6 pause-history/freshness checks), lint 0 errors/15 warnings; APK signature, CRC, identity/permissions checked. C# implementation and LanWire.kt unchanged. No native device run or confirmed random-pause fix is claimed. |
| N16 | Physical Preview 0.3.3 report | **User text + screenshot:** 1000051207.png / libfile_291270a85d548191b7886ee9371fb42e. PC 10.203.240.201:49174, phone Wi-Fi 10.203.240.7/24, all stages through INPUT_CHANNEL; pause history PC: Fresh phone input stopped — tap Resume. Touch mode remains PC · WI-FI connected. Establishes the bridge source-deadline expiry path, not a radio/scheduling root cause. |
| N17 | Receiver 0.3.1 checks and publish | **Build-host pass:** 37 network +21 core checks; real event-driven bridge pump/protocol exercised over loopback stream; Windows x64 Receiver/Host self-contained publish; package CRC/digests/PE validated. Separate real-process pipe check remains blocked by Linux SocketException 13. Native Windows/driver/game resolution of this update is unobserved. |
| N18 | Continued pause after 0.3.1 | **User screenshot:** 1000051223.png / libfile_a5edc87962e08191bb445ec4daf2f284. Connected Touch mode, phone 0.3.3, Input source deadline expired; UDP 99ms, valid 99ms, drop None. Processing gap established; radio/sender/PC cause not isolated. |
| N19 | Feedback blocking regression and fix | **Build-host reproduction:** the old inline-feedback path fails with continuous valid source input and 90 ms delayed feedback. The corrected receiver passes this scenario, increasing receive sequence, true-silence expiry and cancellation/new-session recovery. Final network suite 41 pass; Core 21 pass; Windows self-contained publish/package checks pass. Physical Windows pause resolution unobserved. |
| N20 | Paired but Resume permanently unavailable | **User screenshots:** Receiver0.3.2/phone0.3.3 show Clock ready, Received3011/Applied0, WAITING and contradictory tap-Resume text. User reports same fault once on0.3.1; reopening now does not recover. Actual output blocker unisolated. |
| N21 | Readiness correction and controller recovery | **Build-host:**46 network checks pass. Latched pre-pair output watchdog failure remains visible; healthy network cannot arm unavailable output; replacement preserves pairing and neutral until explicit Resume. Native Windows recovery pending. |
| N22 | Manual recovery confirmed; driving pause persists | **User:** Restart controller restores Resume. Screenshot1000051234.png shows neutral-wait pause message; original physical stop cause unisolated. User explicitly authorizes planned automatic output recovery. |
| N23 | First-reason regression and bounded auto recovery | **Build-host:** old0.3.3 masks source-expiry with neutral wait (expected FAIL).0.3.4 passes57 network checks with retained first reason, bounded release-only recovery, same session neutral until explicit Resume. Physical recovery/stability pending. |
| N24 | Three distinct phone observations in overlapping reports | **User:**feedback166ms, inactive +4.617s, source expiry99/99/None +286.917s. Successful pairing steps; PC version not independently exposed. Physical first cause unisolated. |
| N25 | Android Resume/ACK source study | **Analysis:**two executable event-model witnesses for premature Resume against armed view and old ACK clearing newer intent. Not compiled Kotlin/JVM/device regression and not a delivered fix. Application sources unchanged; next implementation/tests documented. |
| N26 | Android0.3.4 implementation and build | **Build-host:**49 compiled JVM tests including150 threaded iterations; original wire fixtures and freshness bounds pass. Signed Preview0.3.4/code7 assembly and lint0errors/15warnings; same installed signer. Scoped Wi-Fi request, neutral-echo proof and pause timings implemented. Native phone/game pause resolution pending. |
| N27 | Android0.3.4 physical pause report | **User:**12retained pauses over82.524s between first/last listed event, plus Epoch screenshot; six frozen sender/UI timings as above. History bounded; no full-session rate or uniquely isolated physical cause. PC version not reported. |
| N28 | Receiver0.3.5 correction and verification | **Build-host:**old clock-refresh regression fails; final67network/21core checks pass. Original admission-driven status path retained; no new heartbeat. Windows publish/package pass;40Android files unchanged. WifiLock requirement already implemented/reviewed; physical outcome pending. |
| N29 | PhysicalReceiver0.3.5 result | **User:**PCversion0.3.5 confirmed; two unique pauses60.021s apart, feedback164ms and sourceexpiry101/101/None. Timely frozen sender/UI. PC and phone hotspots both tried; same issue. WAITING shown, duration unknown. Cause still unisolated. |
| N30 | Capture companion0.1.0 | **Build-host:**16fake-native orchestration checks pass, Windows publish/runtime/package checks pass. Applications unchanged. Actual Windows NIC capture pending; no pause fix claimed. |
| N31 | Capture0.1.0 native preflight failure | **User logs:**two attempts, native commands exit0; Packet Filters/None rejected before any capture/filter mutation. NoETL/PCAPNG. Parser defect established, no new pause evidence. |
| N32 | Capture0.1.1 correction | **Build-host:**actual-output regression fails before/passes after;19orchestration checks, Windows publish/runtime/package verification pass.63application files unchanged; native recording still pending. |
| N33 | Native0.1.1 counters without packet records | **UserZIP:**commands exit0, filteredRx4300/Tx1319, approximately74.544s, butETL3metadataevents/PCAPNG0packetrecords. OriginaltoolreportedResult0. NICcounting/nativecleanup verified; no timestamped pause data. |
| N34 | Capture0.1.2 recording validation | **Build-host:**24orchestration/format checks inclactualzero-PCAP fixture; Windowspublish/runtime/package pass. Largerstandardfileceiling/passive5srecordercheck; existing63appfiles unchanged. Native0.1.2retention pending. |



**Not yet qualified:** host/app crash cleanup, frozen-host termination on real Windows under load, driver owner-death behavior, latency distributions, physical Wi-Fi behavior, game pedal independence and Android ergonomics. Normal button release and timed reset do not prove abrupt-crash safety.

## 5. LFS input recovered after PC restart; cause remains unconfirmed

Latest user direction, revision 5:

> “Please skip this diagnostic bullshit, I told you everything works and it shows in the game. Please proceed to the next step”

This overrides the previous assistant's insistence on another vehicle-response check. Record PC/LFS as the working development baseline, stop that diagnostic sequence and continue product implementation. The Android prototype has now been implemented and built. Detailed crash/freeze and production-backend qualification remains recorded; it does not block the isolated phone UI.

Prior recovery observation, revision 3:

> “Never mind. Lfs seems to read the inputs now after I restarted the pc”

Record this as user-reported recovery following a machine restart, not a proven diagnosis or permanent fix. No new application/driver build was supplied between D03 and this report. The user later accepted the working setup. Continue the Android/network implementation; do not revive the obsolete no-input diagnostic sequence.

Earlier precise observation during the failure:

> “It shows 32767. And status says ‘XInput readback matches’.”

After another fresh game launch/controller-reset attempt, the user reported:

> “Nope, nothing on lfs still.”

LFS screenshot settings at the time of investigation:

- Wheel / joystick controls selected; one Xbox 360 Gamepad detected.
- Axes / FF available axes: **1 X**, **2 Y**, **3 Z**, **4 RX**, **5 RY**.
- **Steer -> axis 1**, invert 0, range 0–100%.
- **Thr / Brk Combined -> axis 3**, invert 1, range 5–95%.
- Throttle/brake axes set to **combined**. Input when window inactive shown **on**.
- Force feedback originally yes; user was subsequently instructed to set it to **no** during the failed reconnect attempt.

During the earlier failure, output reached the Xbox XInput state while the game did not show changing axes. The later D03 capture established working x64 DirectInput outside LFS, and G05 reports recovery in the game after reboot. No detailed driving-session report is inferred beyond the user's acceptance of the working setup. These observations do not identify whether acquisition, driver initialization, process context or another factor caused the earlier issue.

**New evidence, revision 2:** The first live InputCheck report now independently confirms that **x64 DirectInput receives changing steering with LFS closed**, using a single enumerated Xbox controller and error-free acquisition/state reads. Its DirectInput X starts at 32767, reaches 65535 at approximately 6.67 seconds, then returns to 32767 at approximately 11.67 seconds. The five-second change is also visible in XInput slot 0. Do not continue calling the x64 DirectInput path generally broken or missing.

The capture's initial XInput values include small nonzero stick coordinates (LX initially -3356), then the full steering pulse and final zero. The origin of that initial baseline is not established. Do not infer additional physical controllers, interception, drift or a reader failure from it alone. Slots 1–3 report XInput code **1167** and no successful reads; these are unoccupied slots in this capture, not evidence that slot 0 failed.

Screenshot evidence: `1000051167.jpg`, [saved capture image](https://chatgpt.com/library?file_id=libfile_1f86a1bc54008191b0653e8d10233d87&account_id=personal). The raw text file has not been uploaded; these observations are transcribed from the user's image.

Earlier hypotheses included acquisition/read failure, legacy state mismatch, a stale/incorrect game instance, per-process input interception, 32-bit-specific hooks or settings. None was established as the cause. Do not continue investigating those hypotheses while input works unless a new symptom warrants it.

Xbox triggers can merge onto a single signed axis under DirectInput. That is a **separate** issue: it can explain combined pedals but cannot explain missing steering. The opposite-direction combined-pedal response has since been user-confirmed in LFS. Do not simply switch to “separate” and assume this fixes compatibility.

## 6. Exact next step:install Android Preview0.3.4 and use real driving evidence

Keep PC Receiver0.3.4. Install new signed Preview0.3.4 over existing Preview (same identity), scan a fresh QR, wait for acknowledged neutral readiness, Resume and make fresh touches. The old model's two ordering hazards now have production coordinator coverage. If a real pause remains, read the retained reason and timing snapshot; distinguish sender/UI gap, PC residence/processing and feedback receipt. No old driver/LFS/network baseline repeats. Physical stability/native lifecycle/Wi-Fi effectiveness remain pending.

### Historical study implementation plan (now implemented in Android0.3.4)

Read PAUSE_STUDY_2026-11-01.md and the two event-model witnesses. Implement/test coherent Resume/ACK state transitions first, respecting real focus/background stops and fresh contacts. Add disabled reasons and bounded timing evidence; evaluate scoped low-latency Wi-Fi with support/activation limits. Preserve original leases. No need for another PC-only restart patch or repeat of already supplied screenshots. A new APK must be built/tested/signed with existing Preview identity before claiming an implemented correction. The physical source/feedback gap cause remains open.

### Historical0.3.4 recovery step (prior delivered scope)

Install full0.3.4 PC ZIP in the existing receiver folder; keep phone0.3.3 and driver. Pair normally and allow persistent output unavailability to recover automatically. Tap Resume when ready, with fresh contacts. Original pause reason is now retained. User already confirmed manual recovery; no need to repeat it as a diagnostic. Native auto-recovery and driving stability remain pending. Genuine repeated failures exhaust two attempts and show actionable status; avoid restart loops.

### Historical0.3.3 readiness step (superseded)

Install the complete 0.3.3 PC ZIP in the existing receiver folder, verify title0.3.3 and pair with unchanged phone0.3.3. If WAITING persists, use **Restart controller** on PC, wait for readiness, then tap phone Resume and make fresh touches. If restart cannot recover, use the actual new output reason; do not request old driver/network diagnostics. Physical recovery and driving-stability result remain unconfirmed. Read RECEIVER_033.md.

### Historical 0.3.2 step (superseded by readiness update)

The prior screenshot and current timing report have both been supplied. Do not ask for another identical screenshot or repeat old Windows driver/LFS/pairing diagnostics. The new bounded feedback worker addresses an actual reproduced code defect; its relevance to the physical gap remains to be confirmed.

1. Close the receiver.
2. Extract **drivebench-wifi-windows-x64-0.3.2.zip** and copy all files into the **existing receiver folder**, replacing previous files. Root-level ZIP contents have no extra enclosing folder; keep the Receiver.exe path so existing firewall permission applies.
3. Verify window title **0.3.2**, Start receiver, scan a fresh QR with installed phone **Preview 0.3.3**, approve, Resume; start receiver before LFS.
4. Drive normally. If it still pauses, use the existing retained Connection → Connection details report. Do not declare a proven radio fault based only on handled-UDP gap. Further work may need sender timing / Wi-Fi power and PC scheduling evidence.

What was changed and checked:
- Remove inline awaited feedback transmission from input receipt. Receive only queues a latest status using nonblocking TryWrite; a separate worker does send/rate waits.
- Capacity one waiting status plus one in flight, DropOldest and post-delay coalescing; nominal 20 Hz pacing and fresh send-time timestamp/HMAC. No copied key material in queue.
- Per-session cancellation and identity recheck prevent a canceled old peer's pending work or send errors from affecting a replacement peer. Regression includes closing a blocked peer and new-session neutral feedback.
- Keep 100 ms source deadline, 50 ms UI/sensor freshness, 40 ms packet admission, clock confidence, 150 ms feedback/progress policy, neutral release, epochs and manual/fresh-contact re-arm.
- Android, Core and output-Host implementation unchanged. A Host restore lock only adds an empty win-x64 target graph, with the same exact managed client version.

Verification: expected-fail before log/source plus passing **41 network checks** (all prior 37 +4 isolation/loss/cancel checks), **21 core checks**, final Windows x64 self-contained Receiver/Host publish. Published Transport DLL equals the one used by the completed suite; PE x64, runtime, required Channels DLL, ViGEm baseline DLL, WPF merge, ZIP CRC and file digests checked. Prior Linux separate-process pipe restriction is recorded and not rerun for unchanged Host/Core; no actual Windows/driver run of 0.3.2 or guaranteed pause resolution is claimed.

Android low-latency Wi-Fi mode was researched but not added. It is another possible mitigation, not an established cause here. Do not claim a WifiLock or battery setting was implemented or blame custom ROM without evidence. Keep the installed phone for this isolated PC correction.

Read **RECEIVER_032.md**, **RECEIVER_032_BUILD_VERIFICATION.md**, **verification/wifi-0.3.2**, **WIFI_PROTOCOL.md**. Old 0.3.1 notes remain historical. No GitHub repository/Actions run exists.

### Historical connection setup, now resolved in latest observation

### Previous TCP reachability failure

The user enabled the app's network access and supplied this new physical report (Android 0.3.2):

```text
DriveBench Android 0.3.2
Connection steps:
- PC 10.240.77.201:49174; new pairing
- Default route: Wi-Fi=true, cellular=false, VPN=false
- Selected Wi-Fi; local IPv4=10.240.77.40/24
- TLS_CONTEXT
- WIFI_BIND
- TCP_CONNECT
- FAILED TCP_CONNECT
Error: TCP_CONNECT: ErrnoException: isConnected failed: EHOSTUNREACH (No route to host)
```

Screenshot `1000051202.png`, Library `libfile_cfbc786947ac8191a7835e1fd976eee1`, corroborates the error and disconnected/paused UI. The changed stage and default-network flag demonstrate that the phone now passes socket creation/binding. Accept the user's same-Wi-Fi statement. A shared /24 establishes address-prefix match, not confirmed device-to-device communication. EHOSTUNREACH can result from an unreachable peer or network rejection; it does not by itself prove Windows Firewall, router isolation, or a faulty bind implementation. TLS/QR approval and UDP have not yet been reached.

Next targeted action:

1. Keep the existing **Windows Receiver 0.3.0** running; its current selected Wi-Fi address must match the newly scanned QR. Reopen the receiver after an address/network change because its adapter list is populated at launch.
2. Windows Security → Firewall & network protection → Allow an app through firewall → Change settings → Allow another app → Browse to the **actual extracted DriveBench.Receiver.exe** → Add; enable **Private**. This is the new TCP/UDP listener executable, independent of historical local test executables. Do not disable the firewall or make a blanket port exception.
3. The active network profile must match the Private exception. Set Wi-Fi to **Private only on a trusted/home network**. Do not advise treating an unknown shared/school/guest network as trusted merely to connect.
4. Create/scan a fresh QR and observe whether the PC approval prompt appears. A changed failure stage is progress, not full pairing proof.
5. If the same EHOSTUNREACH persists after that specific exception, determine whether this is home-router Wi-Fi, guest/shared/managed Wi-Fi, or another device's hotspot. Client/AP isolation can prevent peers on the same Wi-Fi from communicating. Choose a controlled alternate local link or a targeted PC-to-phone reachability check based on that fact, rather than another speculative APK. Do not request old driver/LFS diagnostics.

Source checked: Receiver MainWindow populates adapters once, and RemoteReceiver binds TCP 49174 and UDP 49173 to the selected address. QR generation happens after listeners start, so a fresh QR confirms successful local listener startup at that time; it does not confirm inbound reachability. The receiver does not install firewall rules. Android failure is at raw.connect after Wi-Fi-bound socket creation, before TLS handshake.

No code or binary change for record revision 10; compatible versions remain Android 0.3.2 / Windows Receiver 0.3.0. Physical end-to-end pairing and game control remain pending. Prior build results stand; no build or native test rerun was necessary for this evidence-only update.

### Prior resolved stage: crDroid app network access

The previous user report used the same addresses but default Wi-Fi=false and ended at WIFI_BIND with `SocketException: socket failed: ECONNREFUSED`. Android Network.bindSocket forces the lazy socket descriptor to exist, so this was not a PC TCP-port refusal. After the app network access setting was enabled, the new attempt passed that stage. The APK already declares INTERNET and ACCESS_NETWORK_STATE. Switching to Network.socketFactory.createSocket alone is not a justified fix because it also creates and binds a Socket.

Primary references consulted:
- Windows app-specific firewall exception steps: https://support.microsoft.com/en-us/windows/security/firewall/risks-of-allowing-apps-through-windows-firewall
- Windows network profile scope: https://support.microsoft.com/en-us/windows/security/windows-security/firewall-and-network-protection-in-the-windows-security-app
- AP isolation prevents same-Wi-Fi peers communicating: https://www.tp-link.com/sg/support/faq/2089/
- Firsthand crDroid network-access setting resolution: https://github.com/termux/termux-app/issues/3888 (comments 15–16).
- Exact earlier Android socket error when app network access is denied: https://bugs.kde.org/show_bug.cgi?id=517964.
- Android Network implementation: https://android.googlesource.com/platform/packages/modules/Connectivity/+/refs/heads/android15-release/framework/src/android/net/Network.java.

Read **ANDROID_032_BUILD_VERIFICATION.md**, **ANDROID_031_BUILD_VERIFICATION.md**, and **WIFI_PROTOCOL.md** for the unchanged code/protocol baseline. Prior screenshot identities remain in earlier evidence and artifact sections.

### Historical diagnostic procedure, retained only if input fails again

The user has **drivebench-input-path-check.zip**, InputCheck **0.1.2**, approximately 450 KB. It adds a read-only observer, not a new output host or driver. The first capture has been returned and passed with LFS closed (D03).

Original instructions, already completed for D03:

1. Close **LFS**, but keep **DriveBench's ViGEm test host running**.
2. Extract the ZIP into the existing folder containing **DriveBench.App.exe**.
3. Run **Check-input-path.cmd**, then press a key when prompted.
4. During its **25-second capture**, return to DriveBench, set **Steering +100%, Brake 0%, Throttle 0%**, then click **5-second game test** once.
5. Notepad opens `%LOCALAPPDATA%\DriveBench\input-path-console.txt`. Send the **SUMMARY** and any **ERROR** lines. Preserve that report before repeating; each run overwrites it.

The reader enumerates attached DirectInput game controllers (sampling limit eight), logs identity and setup/HRESULT results, requests **background/nonexclusive** access with its own hidden top-level HWND, polls successful states and all four XInput slots at 50 ms intervals, and reports ranges/changes/error counts. It creates no controller, submits no input, changes no calibration, and uses no network connection. A separate 45-second timeout stops a hung reader. The observer is **x64**; a pass does not prove a 32-bit game's path.

| Captured result | Next investigation |
| --- | --- |
| XInput LX changes and the matching DirectInput X changes | Focus on LFS configuration/acquisition, game architecture and per-process interception. Compare identity if multiple devices exist. |
| XInput changes, DirectInput acquisition/read fails | Use actual HRESULTs to select the next fix; preserve the failing stage. |
| XInput changes, successful DirectInput reads remain fixed | Investigate device identity and legacy state/report compatibility; do not count a fixed zero or center as a read failure without its result code. |
| Neither API changes | Inconclusive recording unless nonzero output during that same interval is independently confirmed. |
| No DirectInput device enumerates | Record that observation separately from XInput availability; do not infer that ViGEmBus is missing again. |

**Superseded comparison; use only if the no-input failure recurs:** Keep DriveBench's ViGEm host running. Open LFS on Options -> Controls -> Axes / FF in windowed mode, with Force feedback no. Run the same `Check-input-path.cmd` again, **leaving LFS open despite the launcher's original first-run instruction to close it**. During the 25-second capture, set DriveBench steering +100%, pedals zero, click its five-second test, and promptly focus the LFS window. Request the new SUMMARY/error lines and the line **LFS process present at capture start**, which should now be True if the executable's process name is LFS.

This comparison checks whether running/focusing LFS changes the external reader's ability to acquire/read the controller. If both APIs still receive the pulse while LFS's own available X axis remains fixed, focus the next investigation on the game process/configuration, its architecture and loaded input-library context. If successful reads stop only while the game is open, inspect actual error codes and access/interception hypotheses. The reader is an extra client, so an access error is evidence about that concurrent setup, not by itself a proven cause of LFS's original failure.

Do not reinstall ViGEmBus or change hardware assumptions based on the successful first capture. Do not repeat the LFS-closed capture without a new reason. No new driver or application build is required for this comparison.

## 7. Durable deliverables and identities

Use these links or attach downloaded files. A new chat should read the file it actually receives, not rely solely on this table. Scratch paths are historical implementation locations, not cross-chat persistence guarantees.

| Artifact | Role | Durable link |
| --- | --- | --- |
| android-driving-controller-architectural-blueprint.md | Comprehensive architecture and four development phases | [Blueprint](https://chatgpt.com/library?file_id=libfile_40fa1adee3508191ba1110f718f37af1&account_id=personal) |
| drivebench-windows-x64.zip | Original runnable Windows 0.1.0 package, ~61 MiB | [Windows package](https://chatgpt.com/library?file_id=libfile_5a2cb41b52a08191bb4fe3047c0e918c&account_id=personal) |
| drivebench-phase1-source.zip | Original source/workflow; predates both new diagnostics | [Original source](https://chatgpt.com/library?file_id=libfile_5b842225cd588191ac30cbdd8b672e04&account_id=personal) |
| drivebench-diagnostic-update.zip | Startup probe 0.1.1, already used successfully | [Startup diagnostic](https://chatgpt.com/library?file_id=libfile_03c57546a5948191931c744269099ca8&account_id=personal) |
| drivebench-input-path-check.zip | Read-only InputCheck 0.1.2; LFS-closed capture passed; comparison superseded after reboot recovery | [InputCheck](https://chatgpt.com/library?file_id=libfile_dbfd875351cc8191b24a756b2486f646&account_id=personal) |
| drivebench-project-checkpoint-2026-10-31.zip | Current complete source/docs checkpoint, including Android/Windows Wi-Fi source, Gradle wrapper, workflows, protocol documentation, verification evidence and this handoff | [Current source checkpoint](https://chatgpt.com/library?file_id=libfile_6848d310ed4081919d476be583bce782&account_id=personal). SHA-256 inventory is inside the ZIP. |
| drivebench-android-0.2.0.apk | Historical offline-only phone preview | [Historical 0.2.0 APK](https://chatgpt.com/library?file_id=libfile_ee3ee079799c8191b836ffd02b9d7f78&account_id=personal) |
| drivebench-android-0.3.0.apk | Historical first network-capable Android build, with the default-network selection bug | [Historical APK](https://chatgpt.com/library?file_id=libfile_0a01f221ead88191af6d81d965d1943f&account_id=personal) |
| drivebench-android-0.3.1.apk | Historical selection/status correction; real pairing still failed | [0.3.1 APK](https://chatgpt.com/library?file_id=libfile_f0be5260b6a08191b02a95b215a8bcc4&account_id=personal) |
| drivebench-android-0.3.2.apk | Observed working phone baseline/fallback with intermittent pause fault; same Receiver 0.3.0 | Delivered alongside revision 8; resolve by exact filename if needed. Hash below. |
| drivebench-android-preview-0.3.3.apk | Previous installed Preview; superseded by in-place0.3.4 update | Delivered with revision 12; resolve by exact filename. |
| drivebench-android-preview-0.3.4.apk | Current phone candidate; same Preview identity, code7; keep Receiver0.3.4 | Delivered with revision18; resolve exact filename. See ANDROID_034.md and build evidence. |
| drivebench-preview-development.keystore | Private development update identity for preview builds; excluded from source ZIP | Saved separately with revision 12; resolve by exact filename. |
| drivebench-wifi-windows-x64-0.3.0.zip | Current matching standalone Windows receiver/Host/runtime package | [Windows Receiver 0.3.0](https://chatgpt.com/library?file_id=libfile_bd406d8386ec8191aff32d47a050925a&account_id=personal). Hash below. |
| drivebench-wifi-windows-x64-0.3.1.zip | Previous PC candidate; user reported continued pauses | Delivered with revision 13; resolve by exact filename. Root-level program files; copy into existing receiver folder. |
| drivebench-wifi-windows-x64-0.3.2.zip | Previous candidate; user now reports paired WAITING blocker | Delivered with revision 14, resolve by exact filename; phone 0.3.3 unchanged. |
| drivebench-wifi-windows-x64-0.3.3.zip | Previous PC; manual recovery user-confirmed, pauses continue | Delivered with revision15; installed phone0.3.3 unchanged. |
| drivebench-wifi-windows-x64-0.3.4.zip | Previous PC candidate; bounded automatic recovery and first pause cause retained | Delivered with revision16. |
| drivebench-wifi-windows-x64-0.3.5.zip | Current PC candidate; clock interval intersection and version reporting; no new heartbeat | Delivered with revision19; keep Android0.3.4. |
| drivebench-network-capture-0.1.0.zip | Previous companion; incorrectly rejected the user's empty filter list | User preflight failure; superseded. |
| drivebench-network-capture-0.1.1.zip | Previous companion; nativecountingworkedbutexported0packetrecords | Userresultnowrecorded; superseded. |
| drivebench-network-capture-0.1.2.zip | Current companion; passive recorder-check and nonempty packet validation | Deliveredwithrecord22; nativepacketretentionpending. |

Known binary ZIP SHA-256 values:

| ZIP | SHA-256 |
| --- | --- |
| Original Windows package | `98989e21d1e233207a711db15c8e5e379d6d069f9ffc270f19de42ff3126734d` |
| Original source package | `17c2976cb301f684cec40f4d1ab4c8cc56b4edd6d90418fb49600d8be58fdbe9` |
| Startup diagnostic 0.1.1 | `232f1d61ab8914af3d6cf5a90d6e8144be8ae81d1d18a8a98e978e0ed8f7ed05` |
| InputCheck 0.1.2 | `3e138a4e523bb4c72dbb397e16cb93fd9b948fe86437222750a603e56952d9f9` |
| Android 0.3.0 APK (4,597,008 bytes) | `d07185b3b918d4ba37568e8da818b54aa2f5fc294d2e932360bc6c88802a20d3` |
| Android 0.3.1 APK (4,630,174 bytes) | `a5112745a0e163db27650f87caa0c72025c0e48f517940518234ee25dd2b6dc9` |
| Android 0.3.2 APK (4,635,557 bytes) | `bff1ffeb5d7ac68eeb912b81faa52942ffac99bedffba5032b3bcc7d06b9d1cb` |
| Android Preview 0.3.3 APK (4,559,995 bytes) | `ed25ea047a65973838f9e486fde62dd23c2fd351d8e01a870966282422eac69a` |
| Android Preview0.3.4 APK (4,669,841 bytes) | `8797a16a61833299e58d8120e759a1236e81d29344ead9188495d473fbd42459` |
| Windows Receiver 0.3.1 ZIP (63,573,866 bytes; 422 files) | `ccd9d05dec9900f497d268e3e12329629c5397d94814ff158b97d373a6b8999d` |
| Windows Receiver 0.3.2 ZIP (63,577,360 bytes; 422 files) | `15155896176c82e374cbf89f591d8801c5e6b1535761168003d613b45580dd92` |
| Windows Receiver 0.3.3 ZIP (63,379,011 bytes; 422 files) | `a047684473b55482f58b77d3575ebde16f64afaa331567177098982ac23a4ad7` |
| Windows Receiver0.3.5 ZIP (63588604bytes;424files) | `8c6b479e96601a01316b00be5533d31f66409a52bde3da22908a34ffe8c8f8f9` |
| Windows Receiver 0.3.4 ZIP (63,381,986 bytes; 422 files) | `7b684e7a4f04ff924bececd45d1328e2a0a5a63b9509b341e22854cec6a8d8ed` |
| Preview development keystore | `915e81bcc88de55b49aec4ec487302486851637eda5bd067d4a24b059e7d13e1` |
| Windows Wi-Fi 0.3.0 ZIP (63,492,149 bytes) | `009e95eefd225f8e8d8e6f89b4c6ac3c9a4ff316be740159b93c1fa7909e3314` |

The checkpoint preserves the original documents, including older verification notes. Those historical notes may still label tests as pending that this newer record marks user-confirmed. Use this dated handoff plus current evidence to reconcile them. The Windows workflow now builds the new Wi-Fi receiver, runs network and optional separate-host checks and packages the WPF runtime safely. It has not been run in a repository. Historical diagnostic companions remain separate.

## 8. Source architecture and build facts

Original development source root: `/workspace/scratch/974e42180762/drivebench-phase1`. The checkpoint's source root is the directory containing `global.json` and this file.

| Project | Purpose |
| --- | --- |
| src/DriveBench.Core | Explicit binary IPC layouts, report normalization, input lease/epoch safety state |
| src/DriveBench.Host | Independent output owner, named-pipe receiver, 8 ms nominal output loop, optional ViGEm backend |
| src/DriveBench.App | WPF exerciser, sliders, hold/release and five-second timed input, host supervision |
| src/DriveBench.Diagnose | Neutral-only startup probe, 0.1.1 |
| src/DriveBench.InputCheck | Read-only DirectInput/XInput comparison, 0.1.2 |
| tests/DriveBench.Tests | Console core verification suite, 21 checks |
| tests/DriveBench.Integration | Actual named-pipe dry-run integration test; built but not passed on the restricted Linux host |
| .github/workflows/build-windows.yml | Pinned Wi-Fi receiver build/check/package workflow; provided, no remote run |
| src/DriveBench.Transport | DRC1 codec, clocks/admission, pinned TLS/UDP receiver, separate Host bridge/supervisor |
| src/DriveBench.Receiver | Native WPF Wi-Fi receiver, adapter choice, one-time QR/local pairing approval and Stop |
| tests/DriveBench.NetworkTests | 29 deterministic/live loopback checks; optional actual pipe bridge checks for Windows |
| scripts/package-wifi.ps1 | Self-contained receiver/Host merge preserving WPF WindowsBase.dll |
| android | Native Kotlin phone app, isolated input engine and 7 JVM checks |
| .github/workflows/build-android.yml | Pinned Android build/test/lint workflow; provided, no remote run claimed |
| ANDROID_BUILD_VERIFICATION.md | Historical offline 0.2.0 APK verification |
| NETWORK_BUILD_VERIFICATION.md | Historical matching 0.3.0 build and execution evidence; unchanged Windows package |
| ANDROID_031_BUILD_VERIFICATION.md | Prior selection/status correction and 21-check results; real pairing later failed |
| ANDROID_032_BUILD_VERIFICATION.md | Current detailed-error scope, unresolved native failure and 25-check results |
| WIFI-GETTING-STARTED.md / WIFI_PROTOCOL.md | Current end-user setup and implemented transport contract |

Build details:

- SDK **10.0.403** pinned in `global.json`; Windows package runtime **10.0.14**. Original App/Host version **0.1.0**.
- Native Android implemented in **Kotlin** under `android` (0.3.0). PC receiver/exerciser: **C#/.NET**, WPF for current UI.
- ViGEm client **Nefarius.ViGEm.Client 1.21.256**, exact NuGet package; retired, experimental. Official bus installer recommended was **ViGEmBus 1.22.0**. No driver is bundled in our packages.
- InputCheck bindings: Vortice.DirectInput/DirectX **3.8.3**, Mathematics **2.1.0**, SharpGen.Runtime/COM **2.4.2-beta**; resolved hashes retained in `packages.lock.json`.
- InputCheck references WPF to reuse the existing package's Windows Desktop runtime consistently. It has a console interface and a hidden native HWND; it does not implement a WPF test UI.
- Small companion ZIPs reuse the original runtime. InputCheck's shared runtime assets were verified byte-for-byte against the original Windows package; new files avoid replacing the App/Host or their notices.
- A downloaded SDK was available at `/workspace/scratch/974e42180762/dotnet-sdk/dotnet` during development. It is **not** included in the source checkpoint. A new environment must obtain the pinned SDK through a supported build route.

Typical source verification/build commands for a developer environment:

```text
dotnet run --project tests/DriveBench.Tests -c Release
dotnet publish src/DriveBench.App -c Release -r win-x64 --self-contained true
dotnet publish src/DriveBench.Host -c Release -r win-x64 --self-contained true
dotnet publish src/DriveBench.InputCheck -c Release -r win-x64 --self-contained true
```

Do not indiscriminately overwrite Windows Desktop runtime files with console runtime facades when merging publish outputs. The Windows workflow's final merged package has not yet been CI-qualified. Do not claim a GitHub build passed without an actual run result. Restore lock files can change with the runtime identifier; a prior strict locked-mode publish failed with NU1004. Exact package versions are pinned, but universal locked-mode publishing is not solved.

### Current local safety/protocol facts

- Fixed-size **40-byte InputFrame** and **40-byte HostStatus** are **local named-pipe records**, not the future network protocol.
- The historical exerciser sends state on a nominal 20 ms timer. New HostConnection pumps the latest admitted expiring state nominally every 16 ms; it retains the original absolute source deadline. Host submits on a nominal 8 ms loop; independent status writer is nominally 40 ms.
- State has a **100 ms absolute lease**. A missed deadline latches neutral. A new neutral epoch plus deliberate input is required to resume; fresh data cannot conceal a previously expired lease.
- App supervisor checks actual Host report-loop completion progress, not only message arrival. It terminates an owned Host after nominal **150 ms** missing progress. This timing needs real hardware/load qualification.
- Host input ownership is separate from WPF UI. Pipe EOF triggers neutral/cleanup; abrupt native crash and driver-owner cleanup remain pending tests.
- Five-second test deliberately survives normal app deactivation to allow switching to a game. Ordinary hold/release and Stop/Esc clear input. No automatic input sweeps.
- XInput readback checks the controller's actual user index and compares steering, both triggers and other neutral fields. Do not confuse the textual Armed state alone with nonzero output.
- Implemented 0.3.0 networking uses latest complete authenticated **88-byte input** / **80-byte status**, pinned TLS pairing/control, clock/source health checks and deliberate re-arm. Do not confuse these with the **40-byte local IPC** records. See WIFI_PROTOCOL.md for actual defaults and process-scoped pairing limitations.

## 9. Development phases from this checkpoint

1. **Current blocker:** user confirmsReceiver0.3.5; pauses remain. Run capture0.1.2 passive recorder check, then one driving capture if verified. Keep apps unchanged;0.1.1 counted traffic but exported no packet timestamps. Analyze NIC timing/capture-loss metadata before another correction; no new heartbeat.
2. Implement the specific correction supported by that report, then observe real pairing/input/gyro use. Do not describe error reporting or JVM passes as a working physical connection.
3. Improve comfort and measure actual latency/jitter/loss/battery behavior after basic end-to-end operation works. Persistent trust and UX refinement remain future work.
4. Qualify driver crash/freeze cleanup, sustained low-spec load, discrete events/game profiles and a maintained production backend before production claims.

Prior design cautions remain: UDP cannot guarantee zero latency; TCP is appropriate for reliable setup/control even though head-of-line blocking is undesirable for continuously replaced steering state. Do not advertise a zero-lag guarantee. Do not disable Windows driver-signature enforcement, Secure Boot or other security settings to force this prototype driver to work.

## 10. Maintain this record

After each meaningful code change, diagnostic result or qualification milestone:

1. Update the checkpoint date/revision, current blocker and immediate next action.
2. Add the result to the evidence table with its actual source: automated build check, real PC observation, inference, failure or pending.
3. Record new artifact versions and keep the exact code associated with that result.
4. Update the same standalone handoff file rather than creating several conflicting current records. Export a new dated source checkpoint when source changes materially.
5. Before ending/branching a long conversation, ensure the handoff and source checkpoint are available to the user. If a new chat has newer evidence, reconcile it first.

GitHub can later hold source commits, issues, a test log and this file. Until a repository actually exists and a commit is verified, do not describe the project as backed up or built on GitHub.

For ChatGPT Projects, uploaded sources and project instructions can be shared across project chats. Adding the handoff and source checkpoint there can make reuse easier, but explicitly identify the handoff at the start of a continuation. Product reference: https://learn.chatgpt.com/docs/projects. A saved transcript, source backup and current test record serve different purposes; retain all relevant evidence.

## 11. Primary technical references

- LFS downloads and lighter 0.7G OLD GRAPHICS build: https://www.lfs.net/downloads
- LFS control setup: https://en.lfsmanual.net/wiki/Options/Controls
- LFS shortcuts, including Shift+F4 and Shift+C: https://en.lfsmanual.net/wiki/Keys
- XInput versus DirectInput, including trigger merging: https://learn.microsoft.com/en-us/windows/win32/xinput/xinput-and-directinput
- DirectInput cooperative levels: https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ee417921(v=vs.85)
- ViGEm retirement: https://docs.nefarius.at/projects/ViGEm/End-of-Life/
- ViGEm install/health instructions: https://docs.nefarius.at/projects/ViGEm/How-to-Install/
- Official bus installer release: https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0
- Vortice bindings: https://github.com/amerkoleci/Vortice.Windows
- Android Gradle Plugin 8.9 compatibility: https://developer.android.com/build/releases/agp-8-9-0-release-notes
- Android rotation sensors: https://developer.android.com/develop/sensors-and-location/sensors/sensors_position
- Kotlin 2.1.20: https://kotlinlang.org/docs/whatsnew2120.html

Check current primary sources when a future decision depends on evolving OS, Android permission, driver or library support. The observed test results above are historical session evidence, not claims that every platform combination is supported.
