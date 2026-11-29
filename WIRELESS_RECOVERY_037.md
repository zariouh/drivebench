# DriveBench wireless recovery candidate — 1 November 2026

Matched versions: **Android Preview 0.3.5 (code 8) + PC Receiver 0.3.7**. Install both together. This implements the user-approved work packages A and B. It preserves the 100ms source/output deadline; it does not guarantee uninterrupted active output during a longer absence of usable data.

## Install and try

1. Close the running PC receiver. Extract the entire new Windows ZIP into a new folder and run `DriveBench.Receiver.exe` there. Keep the previous folder.
2. Install the new Android APK as an update to DriveBench Preview. It uses the existing Preview signing certificate and application ID.
3. Start the receiver, scan its new pairing QR, and approve the phone on the PC. Tap Resume once, then make a fresh touch as before.
4. Drive normally over the same Wi-Fi. During a brief recoverable interruption the output becomes neutral, the phone keeps the current driving intent and live contacts, and fresh controls restore driving automatically. The Stop button remains available.
5. Explicit Stop, background/focus loss, cancelled gestures, steering-mode/center changes and hard failures still release contacts and require deliberate Resume. A prolonged or rapidly recurring interruption exhausts recovery eligibility and also requires Resume.

The ordinary Wi-Fi acceptance target is ten minutes without an involuntary manual Resume under recoverable jitter. This is not a new hardware test or a request to repeat the old driver/network checks. Connection details now distinguish temporary interruptions and completed automatic recoveries from latched pauses. The existing Desktop receiver timing report remains available. Native phone rendering, actual Windows/ViGEm output and in-game reliability for this candidate still need that real-device run.

## Work package A

The new logical states are Driving, Recovering and Stopped. Source expiry immediately clears the receiver's active deadline and disarms the independent output Host. The Host's original expired-epoch latch is unchanged. A source-expiry callback is typed separately from a hard driver/process/progress fault and carries the expired source deadline; an obsolete callback cannot cancel a newer admitted input sample.

Recovery keeps the original explicitly granted intent only inside a bounded episode. It increments the authenticated network epoch, creating a recovery challenge. The Android networking worker cannot stamp that challenge onto a cached control snapshot. The real input owner must publish a new immutable snapshot after observing the challenge. The receiver requires the original authentication, session, sequence, clock, packet/UI/sensor age and source-deadline checks, conservative source production after the challenge, matching steering mode, and an acknowledged new neutral Host epoch. It then accepts the first qualifying full-state packet immediately. This follows the latest instruction to recover as soon as genuinely fresh authenticated input arrives; the earlier proposal's extra two-snapshot delay is not added.

| Limit | Candidate behavior |
| --- | --- |
| Source / independent Host lease | Original 100ms maximum, never renewed by timers or status |
| Packet age | Original 40ms conservative bound |
| Input-owner / sensor age | Original 50ms bounds |
| Feedback / Host progress | Original 150ms detection bounds; brief feedback/input age failures suspend rather than latch |
| Recovery episode | 300ms from the first interruption, while output is neutral until eligible fresh input arrives |
| Healthy hysteresis | 500ms of continuing valid input before a later interruption gets a new episode budget |

Neutral or repeated Suspend requests cannot extend the recovery window. Repeated short recoveries cannot reset the episode indefinitely. Stop cancels eligibility; a late grant cannot revive it. An increasing authenticated Stop from immediately before a challenge is honored despite the epoch race, while replayed sequences are rejected. The Android sender validates its prepared plan against current phase/epoch immediately before sending, so a locally cancelled prepared active plan is discarded. Data already in flight before a remote Stop is observed remains subject to the unchanged deadline; this is not a zero-propagation-delay promise.

Capabilities are negotiated on both sides (`recovery=1`); mismatched old peers are rejected with a matched-version instruction. Input flag32 is temporary neutral/Suspend, distinct from deliberate Stop16. Authenticated status flags16 and32 report Recovering and Rejected respectively. Status remains bounded and paced at the existing rate, driven by actual input, including rejected authenticated input. It echoes the actual handled packet/time and last applied sequence. Rejected neutral feedback cannot establish neutral input proof. It never grants freshness or renews active output. No new heartbeat, synthetic input traffic, retransmission, jitter buffer or send-rate increase is introduced.

## Work package B

The control engine has one owner: Android's actual main input-dispatch looper. A small 16ms Handler task publishes immutable snapshots independently of VSYNC and successful drawing. If that owner actually stalls, publication stops and source freshness still expires. It is deliberately not a background timer that restamps cached input.

The pad uses a SurfaceView with a separate 30Hz graphics thread. Rendering consumes detached immutable controls/contact copies and never accesses or mutates the engine. Numeric UI/readouts run separately at 10Hz and update only changed text/styles. The sensor thread publishes actual immutable sensor samples; sensor timestamps remain independent. A short sensor gap does not unnecessarily discard an otherwise valid gyro center, but stale sensor samples cannot drive.

MotionEvent uptime timestamps are converted conservatively to elapsed realtime, reading elapsed time before uptime and accounting for millisecond resolution. Delayed/future position events cannot be relabelled as newly sampled at dispatch time. Newly dispatched position source time survives into the next control publication; later stationary-contact validation requires actual input-owner progress. Up/cancel is always honored. Surface generations prevent an old drawing loop from restarting after teardown. Explicit surface loss/failure cancels controls on the input owner. Trace sections `DriveBench.input` and `DriveBench.render` are included for device profiling.

## Validation and limits

The current build verification file records the actual checks and package digests. Tests exercise the real Admission state machine and Core InputLease, actual TLS/UDP sessions, the actual HostConnection pump over a loopback duplex stream, Host neutral epochs, stale/cached/old/replayed input, bounded recovery, Stop/late-grant races, finger-up during recovery, a blocked renderer versus a frozen input owner, conservative event times and mismatched peers. Timing scenarios include recorded gap magnitudes55–200ms with explicit synthetic clock bounds; they are not an independent HMAC/clock reconstruction of every historical PCAP.

The 300ms/500ms values are prototype recovery-policy choices tested against these scenarios, not increased active-input leases or universally validated network tolerances. Full native phone system-trace measurements and a physical Windows named-pipe/ViGEm/game run were not available in this build environment. A 150ms absence under a 100ms cutoff necessarily leaves some neutral time. The new behavior removes unnecessary manual recovery for eligible brief interruptions; it does not claim to repair arbitrary radio buffering or deliver hard real-time guarantees.

The previous baseline is Android0.3.4 + Receiver0.3.6. Preserve it for comparison/rollback; Android APK downgrade is not automated. No repository, GitHub commit or Actions run is claimed. Private signing material and toolchain downloads are excluded from source and user packages.
