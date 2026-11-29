# Android Preview 0.3.3 — pause cause retention and UI allocation reduction

**Date:** 31 October 2026, Africa/Casablanca. **PC compatibility:** existing Windows Receiver 0.3.0. **Physical baseline:** Android 0.3.2 already controls the car in LFS; this preview has not yet run on the user's phone.

## Actual reported fault

The user reports random PAUSED interruptions requiring Resume. Screenshot **1000051205.png** (Library **libfile_a7e81bab0964819199038278dc6caa56**) shows **Touch steering**, **PC · WI-FI**, **PAUSED**, **RESUME**, zero steering/pedals and **Stopped — tap Resume on the phone**. Gyro is not the selected mode. This is not evidence of a disconnected PC or a particular root cause. The code maps several local Stop paths to the same generic receiver acknowledgement.

## Change and limits

- Preserve the first pause cause until deliberate Resume. Label explicit Stop, touch cancellation/outside, focus loss, backgrounding, settings, mode, Center and connection-menu actions.
- Record measured UI/sensor/feedback delay when the sender detects an existing freshness failure; latch wanted-driving false and send a deduplicated Stop command under the per-session driving lock. A new frame does not restore a previous driving request before acknowledgement.
- Keep a bounded 12-record in-memory history and show the first cause in the paused bottom hint. Generic PC replies cannot erase it; opening the connection menu while already paused preserves it. The combined connection report remains <=7,000 characters and uses existing QR/credential scrubbing.
- Cache button style state; avoid repeated unchanged TextView assignments and Formatter-based percentages. This removes known unnecessary work but does not establish that GC caused the physical fault.
- Keep 50 ms UI/sensor freshness, 150 ms PC-feedback freshness, 100 ms PC source leases, clock admission, trust, authenticated UDP and fresh-contact/manual re-arm rules. Native gesture/focus loss still releases input.

The preview is a targeted observability/correctness/performance improvement. **The intermittent pause cause and resolution are not physically confirmed.** PC-originated generic Stop remains generic when no earlier local cause was captured; the report does not invent a cause.

## Verification

| Check | Actual result |
| --- | --- |
| assembleDebug | PASS |
| testDebugUnitTest | PASS: 31 tests, 0 failures/errors/skips |
| New pause checks | 6: unchanged frame/gyro/feedback boundaries; Touch ignores absent gyro; disabled/future input; first cause retained across generic PC/menu messages; Resume preserves history; bounded redacted history |
| Existing controls/wire/network presentation/report checks | All existing 25 still pass |
| lintDebug | PASS: 0 errors, 15 warnings |
| APK signature | PASS, APK Signature Scheme v2, single RSA-2048 development signer |
| APK ZIP CRC | PASS |
| Package, launcher, version, APIs | com.drivebench.controller.preview; DriveBench Preview; 0.3.3 / versionCode 6; min 26 / target 35 |
| Permissions | INTERNET, ACCESS_NETWORK_STATE, CAMERA and AndroidX's app-specific internal signature permission; no new platform permission |
| PC implementation and wire format | 14 existing C# implementation files plus Android LanWire.kt byte-identical to the recovered checkpoint |
| Real phone/UI/gesture/socket operation of 0.3.3 | NOT OBSERVED |
| Random-pause root cause or sustained-latency improvement | NOT PROVEN |

APK **drivebench-android-preview-0.3.3.apk**, **4,559,995 bytes**. SHA-256: `ed25ea047a65973838f9e486fde62dd23c2fd351d8e01a870966282422eac69a`.

Preview signer SHA-256: `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`.
Development keystore SHA-256: `915e81bcc88de55b49aec4ec487302486851637eda5bd067d4a24b059e7d13e1`.

## Build and installation identity

AGP 8.9.2 / Kotlin 2.1.20 / Gradle 8.11.1 / OpenJDK 17.0.20 / official base API 35 revision 2 / Build Tools 35.0.0. Gradle distribution SHA-256 and SDK archive checksums were verified. The local Java installation supplied full compiler/linker modules but lacked command launchers; small launchers to its existing javac/jar/jlink/jmod/javadoc modules restored the build tools. Initial SDK metadata and missing-launcher failures were resolved; the final combined assembly/test/lint invocation exited 0. Standard full JDK 17 works in the included CI workflow; no CI run is claimed.

The original development private key was absent from the recovered workspace and checkpoint. The preview is deliberately a separate app and certificate, preserving the original working 0.3.2 installation. It is **not** an in-place update. The separately saved **drivebench-preview-development.keystore** must be reused via **DRIVEBENCH_PREVIEW_KEYSTORE** for future delivered preview updates. See ANDROID_PREVIEW_033.md for identity, default development credentials and setup.

Verification evidence is under **verification/android-0.3.3**: final build log, JVM XML, lint XML and APK/identity validation JSON. No new Windows build or obsolete PC diagnostic was run.
