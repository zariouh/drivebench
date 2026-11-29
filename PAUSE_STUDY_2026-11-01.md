> Historical study checkpoint17. The implementation is now documented in ANDROID_034.md and ANDROID_034_BUILD_VERIFICATION.md. Its model targets the archived Android0.3.3 before-sources.

# DriveBench: study of the three recorded pause events

**Date:** 1 November 2026, Africa/Casablanca  
**Phone:** reported Android Preview 0.3.3  
**Latest delivered PC candidate:** Receiver 0.3.4  
**Scope:** analysis of supplied screenshots/logs, source inspection and an executable event model. Application code, APKs and Windows binaries are unchanged in this study.

## 1. Findings that change the next development step

There are **three unique recorded pause events**. The second connection report repeats the first two entries and adds the third. Their labels identify the conditions observed by the watchdogs; they do not identify three independent root causes.

The transport still has intermittent freshness gaps. The PC-side source-expiry event is the same reported failure class seen earlier. The new feedback-delay entry shows the phone also stopped after its return-channel watchdog exceeded its limit. These can share an underlying input-flow interruption because PC feedback is generated only after accepted phone input.

The inactive-controls entry requires separate investigation. In Touch mode it means a fresh phone snapshot had `enabled=false`; lifting fingers does not disable the controller. Source inspection also exposes two Resume/acknowledgement ordering hazards in Android 0.3.3. A source-level event model demonstrates reachable problematic orderings, including one that selects `INPUT_DISABLED`. This is a concrete development target, **not proof that the user's particular inactive event followed that ordering**.

The next implementation should address Android session-state coordination and measure the stream gaps. Automatic PC controller recovery remains useful for a failed/unavailable output process, but these reports do not establish that process replacement resolves input/feedback timing.

## 2. Deduplicated timeline

The timestamps are the phone's monotonic times. They are suitable for elapsed intervals within the recorded history, not calendar time or direct comparison with Windows timestamps.

| Event | Phone monotonic time | Elapsed from first event | Exact recorded reason |
| --- | ---: | ---: | --- |
| A | 1,053,434,124 ms | 0 | PC input feedback was delayed (feedback age 166 ms) |
| B | 1,053,438,741 ms | 4.617 seconds | Phone controls became inactive |
| C | 1,053,721,041 ms | 4 minutes 46.917 seconds | PC: Input source deadline expired; UDP 99ms, valid 99ms, drop None |

B to C is **4 minutes 42.300 seconds**. C was not the immediate continuation of A a few milliseconds later. These are separate logged stops. Their underlying causes may still overlap.

`PauseHistory` keeps the first observed reason until its current latch is cleared. A new accepted Resume request or a connection attempt clears that latch while retaining historical entries. Therefore B's appearance after A means a latch reset occurred between them; it does not prove that driving successfully resumed, or that B was an automatic consequence of A.

The screenshot/report labels identify Android 0.3.3. They do not expose the running PC receiver's version. Receiver 0.3.4 is the latest delivered candidate; these artifacts alone do not independently verify that version or its automatic-recovery result on Windows.

## 3. What each event establishes

### A. Feedback age 166 ms

`SenderHealth.interruption` chooses the feedback-delay cause after the accepted-feedback age exceeds **150,000 microseconds**, provided the earlier UI/sensor/enabled checks did not select a cause. At this check the phone's accepted-feedback timestamp was 166 ms old. The observation is 16 ms beyond the threshold; it is not an average latency measurement.

The timestamp is updated by the app's feedback thread after parsing/authentication and sequence admission. A gap can include delayed PC generation, queuing, Wi-Fi transit, phone scheduling or receive-thread work. It is not a measurement of radio transit alone.

The receiver's nominal feedback cadence is 20 Hz, or 50 ms between eligible statuses. Crucially, its input loop queues feedback only after an input packet is accepted. If phone sending stops, input admission rejects packets, or PC input processing is delayed, feedback can stop too. The log therefore cannot isolate a PC-to-phone network fault.

The PC's source watchdog can release at about 100 ms, and its control acknowledgement may reach the phone later. A phone-observed feedback timeout at 166 ms does not prove that the PC had remained armed until then. A first recorded observer is not necessarily the first causal event across both devices.

### B. Phone controls became inactive

For this label, `SenderHealth` found a fresh-enough UI snapshot and then `snapshot.enabled=false`. In Touch mode the gyroscope check does not apply.

MainActivity derives enabled state from window focus and whether its control engine is paused. In Gyro mode calibration adds another condition. A fresh disabled snapshot is different from a stale UI update; an over-50-ms UI age would select the UI-delay reason first.

Normal finger release returns axes/pedals to neutral while leaving the controller enabled. This entry does **not** mean the user failed to keep a finger moving. Possible contributors include focus/lifecycle ordering, a paused engine, or inconsistent Resume/ACK state. Existing explicit focus/background/menu reasons may race with the sender's generic enabled-state observation; the generic label does not reveal which flag changed first.

### C. Source deadline expired; UDP 99ms, valid 99ms, drop None

The receiver released because the original input-source deadline expired. About 99 ms had elapsed since its latest handled authenticated input and latest accepted input. The lease preserves the age of the source snapshot and clock uncertainty, so these displayed gaps need not equal exactly 100 ms at expiry.

`UDP` here is an application processing diagnostic, not a network-card arrival timestamp. The counter is updated after endpoint, framing/authentication and packet parsing checks. Packets rejected before that point are outside this diagnostic.

`drop None` is the last authenticated admission-rejection category since reset. It does not prove no Wi-Fi loss, no malformed packets, or uninterrupted phone sending. A source gap could arise from phone sender scheduling, socket send delay, Wi-Fi delivery, PC receive scheduling or another processing stall. The current text does not separate them.

This is the **same observed failure class** as the prior 99 ms source-expiry reports. Its underlying physical origin remains unisolated.

## 4. Two Android ordering hazards found in the source

### 4.1 Resume can be offered against an older armed PC view

`ConnectionPolicy.canArm` currently checks connected, ready, synchronized and fresh feedback, but it does not require the PC view to be unarmed or an earlier stop to be acknowledged.

A valid source-level ordering is:

1. A local stop/pause has produced a fresh disabled UI snapshot. The last PC view still says armed, with arm generation G.
2. The UI offers Resume. `PhoneLink.arm` sets wanted intent and clears the old pause latch, while generation G is unchanged.
3. Before the next UI frame publishes enabled controls, the UDP sender reads the old disabled snapshot.
4. Its generation guard passes because both the snapshot and old armed PC view have generation G. The health predicate can then select `INPUT_DISABLED`.

The event model uses a 10 ms-old snapshot, within the existing freshness bound. This demonstrates a logical false-start path without requiring battery drain, a dead sensor or a changed Wi-Fi network. It does not establish the user's exact timing.

### 4.2 An older disarm acknowledgement can erase a newer Resume request

PhoneLink publishes an ACK's new `view` under `connectionGate`, then separately applies driving-request cleanup under `drivingGate`. Cleanup accepts `previous.armed` as an unconditional reason to clear wanted intent.

A new Resume can enter after the unarmed view is published but before that older ACK's cleanup runs. The cleanup can clear the newer request even when the acknowledgement's command number is older. The model demonstrates command 40 clearing wanted intent for command 41.

This second witness establishes lost intent in the modeled ordering. It does **not**, by itself, reproduce an `INPUT_DISABLED` pause-history entry: the sender only performs that health capture while wanted remains true, and history retains its first observed cause. The two hazards must not be conflated.

### Verification boundary

`verification/pause-study-2026-11-01/resume-interleaving-model.py` asserts the relevant source predicates exist, records source SHA-256 values, and executes the two witness orderings. Its output is `resume-interleaving-results.json`.

This is an explanatory event model. It is **not** a compiled Kotlin/JVM regression, an Android scheduler test, a phone trace or an implemented fix. Application code remains unchanged. Previous build checks remain historical; this study adds no new APK or Windows build claim.

## 5. Implementation order

### Priority 1: make Resume and ACK handling one coherent session state

Use explicit Paused, StopPending, ArmPending and Driving states with a command/request identity and connection generation. Local intents and PC ACKs must transition that state consistently; UI labels and the sender should consume the same immutable state.

- Offer Resume only after a fresh unarmed PC acknowledgement and valid output/neutral/channel readiness. A local pause against an older armed view needs a bounded stop-ack wait.
- Apply ACK view publication and intent cleanup in one coordinated transition. An acknowledgement for an older command cannot erase a newer pending request merely because a previous view was armed.
- Preserve authoritative PC epoch/fault changes even when an older command is acknowledged; do not simply discard all older ACKs.
- Keep sending neutral while permission or a matching fresh UI snapshot is pending. Require the acknowledged arm generation and fresh contacts before driving. Do not retimestamp old snapshots to make them look healthy.
- Keep network I/O outside session-state locks. Choose a consistent ownership/lock order or a serialized event owner to avoid introducing UI stalls/deadlocks.
- Expose the reason for disabled input in its snapshot: paused engine, focus absent, background or uncalibrated gyro. Retain the first meaningful stop transition instead of inferring it later from one Boolean.

Merely adding one lock around the two ACK blocks is insufficient if a newer local request already existed before an older ACK arrived. Merely adding `!view.armed` does not address every publication/cleanup ordering. The command identity and state transition need to agree.

### Priority 2: capture timing at the actual boundaries

Use bounded in-memory counters/event history around real stops, with no per-frame file/UI logging:

| Boundary | Measurements needed | What they help separate |
| --- | --- | --- |
| UI publication | snapshot generation, age, enabled reason, last state transition | lifecycle/state bug versus old UI data |
| Phone UDP sender | intended wake, actual wake gap, send start/completion, sequence | scheduling/send stall versus later delivery |
| PC input handler | authenticated sequence, processing gap, accepted gap, rejection category | delivery/processing versus admission |
| PC feedback worker | eligible/queued status, actual send/completion gap | absent accepted input versus reverse-worker delay |
| Phone feedback handler | admitted sequence, receive-processing gap, echoed input time | round-trip/progress context versus generic feedback silence |
| Output host | progress gap, state/epoch acknowledgement | controller process versus transport |

Existing authenticated feedback already contains echoed phone input timing. That supports an end-to-end elapsed estimate in the phone's clock domain; it does not split one-way radio delay. Feedback queue coalescing can intentionally skip sequences, so sequence gaps alone are not packet-loss counts.

Include the PC receiver version in future connection reports. The current phone report does not verify which PC binary ran. Capture first-observed and relevant peer-reported timing without pretending two clocks have zero uncertainty.

### Priority 3: request Android low-latency Wi-Fi while actively controlling

The current app does not acquire a Wi-Fi low-latency lock. Android provides such a request for latency-sensitive foreground apps. It is a reasonable mitigation to evaluate after the state transition is corrected and timing is observable.

Acquire it only for the applicable foreground connected controller lifecycle and release it on background, disconnect and destruction. Handle unsupported devices, exceptions and ineffective activation without breaking local connectivity. Do not require validated internet merely to keep local phone-to-PC control working.

The Android platform documentation describes foreground/screen/network conditions and vendor WLAN/HAL support; optimizations are implementation specific and can consume additional power. Holding an app-level lock does not prove crDroid or this phone's firmware entered the desired mode. Compare actual gap distributions and pause counts. This is a candidate mitigation, not a diagnosis or guarantee.

### Priority 4: evaluate genuine link stalls after the above

If phone send timing stays healthy but PC handling stalls, investigate the Wi-Fi/PC portion using the new boundary evidence. If sender wake or UI publication stalls first, focus on Android scheduling/state. If accepted input continues but feedback completion/receipt stalls, focus on that return path. Use the evidence to select the next intervention rather than repeatedly reinstalling the driver or restarting a healthy receiver.

The 100 ms original-source/host release and 150 ms feedback/progress thresholds remain the development baseline. Raising them before identifying the gaps could trade a visible pause for longer stale steering/throttle. A heartbeat or neutral packet must not silently renew stale active input. Any later configurable policy requires explicit tradeoffs and fault-injection tests.

## 6. Required regression cases for the Android update

| Case | Expected behavior |
| --- | --- |
| Local stop, old armed view, immediate Resume | wait for acknowledged release; no false inactive stop or reused held controls |
| New Resume races older disarm ACK | old ACK cannot clear the newer request; authoritative epoch changes still apply |
| Repeated Resume taps and delayed ACKs | one coherent pending request; bounded wait and clear status |
| Arm ACK arrives before new UI generation | neutral until matching fresh snapshot; no old-contact replay |
| Pause/focus/background during pending arm | cancel intent, neutral immediately, explicit later Resume |
| Finger release with app focused/unpaused | neutral axes; controller stays enabled |
| UI over 50 ms old or real gyro stale | correct existing stop, original timestamp retained |
| Real feedback silence over 150 ms | feedback stop remains effective and accurately attributed |
| Real PC source deadline expiry | PC neutralizes; later packets never revive held input automatically |
| Lock acquire/release unsupported or lifecycle changes | no leaked lock, broken pairing or false activation claim |

Run compiled JVM state-machine/wire checks and Android assembly/lint before delivering an APK. Use the existing saved Preview signing identity so it updates the installed Preview app. Physical driving, Wi-Fi support, native focus ordering and battery impact remain separate validation.

## 7. Source references

Project sources inspected: `android/.../ConnectionPolicy.kt` (`canArm`), `PhoneLink.kt` (`arm`, ACK handling, UDP sender/feedback receiver), `MainActivity.kt` (frame snapshot, Resume and focus/lifecycle callbacks), `PauseHistory.kt` (`SenderHealth`, pause latch), and `src/DriveBench.Transport/RemoteReceiver.cs`, `InputDiagnostics.cs`, `Wire.cs`.

Official Android references consulted on 1 November 2026:

- [AOSP: Wi-Fi low-latency mode](https://source.android.com/docs/core/connect/wifi-low-latency)
- [Android API: WifiManager.WifiLock](https://developer.android.com/reference/android/net/wifi/WifiManager.WifiLock)

The user's supplied reports are the evidence for the three physical observations. Source predicates and the event model establish the code-level hazards. Neither establishes a unique physical root cause or a completed fix.
