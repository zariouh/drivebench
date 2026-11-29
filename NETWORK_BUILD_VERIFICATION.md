# DriveBench Wi-Fi 0.3.0 — actual verification record

**Date:** 31 October 2026, Africa/Casablanca. **Release scope:** matching Android APK and Windows x64 receiver implementing pinned TLS pairing and authenticated analog UDP input. The existing PC/LFS baseline is accepted as working; no repeat of old controller tests is requested.

## Results

| Check | Actual result |
| --- | --- |
| Android assembleDebug | PASS: version 0.3.0 / code 3, minimum API 26, target 35 |
| Android JVM checks | PASS: 15 tests, 0 failures/errors/skips (8 controls + 7 wire/pairing/pin checks) |
| Android lintDebug | PASS with warnings: 0 errors, 16 warnings |
| APK signature | PASS: Android debug signer, APK v2 signature verifies; same certificate as delivered 0.2.0 |
| APK contents / CRC | PASS: valid ZIP; compiled classes and third-party license/notice assets present |
| Windows Receiver/Transport compilation and publish | PASS: self-contained win-x64 package, final publish succeeds with zero warnings/errors |
| Existing Host publish | PASS: self-contained win-x64 Host 0.1.0 rebuilt from unchanged host/backend/core code |
| Network checks | PASS: 29 checks, including real loopback TCP/TLS/UDP and a bounded in-memory output adapter |
| New named-pipe bridge execution on Linux | BLOCKED: AF_UNIX socket creation denied with SocketException 13. Optional separate-host checks compile but did not pass on this host. This is not a newly observed fault on the user's PC. |
| GitHub Windows workflow | PROVIDED, NOT RUN: includes actual separate-host pipe checks on Windows; no remote repository/build claim |
| Physical Android-to-Windows connection / new WPF/phone rendering | NOT OBSERVED in this build environment |

The 29 network checks include independent Python golden-vector parsing/encoding; altered/truncated/reserved packets; trigger scaling; clock bounds; stale/future packets; neutral-before-arm; replay/epoch rejection; expiration before fresh packet admission; stale UI release; authenticated Stop; feedback authentication; oversized control framing; real TLS and neutral UDP; refusal of a second phone; analog UDP forwarding with finite deadlines; UDP silence while TLS remains connected; refusal to restore held throttle; TLS EOF release; new-session unarmed reconnect; and consumed bootstrap-token rejection.

Kotlin checks additionally verify both independent wire directions, exact scanned-certificate pin enforcement, private-address/URI validation, frozen producer flags, gyro readiness, stop/unarmed neutralization, pointer ownership, pedal neutral gates, calibration/relative quaternions and invalid preference bounds. These tests do not run CameraX, native touch dispatch or Android lifecycle callbacks on hardware.

## APK identity

- File: **drivebench-android-0.3.0.apk**
- Size: **4,597,008 bytes**
- SHA-256: `d07185b3b918d4ba37568e8da818b54aa2f5fc294d2e932360bc6c88802a20d3`
- Package: `com.drivebench.controller`
- Signing certificate SHA-256: `1f10153263ca699c4a0f179eba5ff7cb131c05889d530401913ef47450c30bd6`
- Permissions: INTERNET, ACCESS_NETWORK_STATE, optional-use CAMERA, plus AndroidX's internal signature-level DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION. Camera access is requested only by the pairing scanner. No location/storage/account permission or Google Play services is required.

## Published component hashes

| Component | SHA-256 |
| --- | --- |
| DriveBench.Receiver.dll | `7a06595857c6b931bbbaf95b1a34a0fe4ce91590e75072365d440addd3591c48` |
| DriveBench.Transport.dll | `fac7409ef480fd91d2455e27f5cc9ebf36703c8188f99a376f3b6894f1f4cb69` |
| DriveBench.Host.dll | `60d5f516d1d998ceb8c18ab42cdd91be44de43bf0b939ca1d72c0c7d207ea266` |
| DriveBench.Core.dll | `4c0e533d454e6c9bf43b8399667bd71bd4b023f0161e02841a8969d99e721467` |

The Windows ZIP's file inventory is inside that ZIP. Its outer archive hash is recorded in PROJECT_HANDOFF.md after packaging, avoiding a self-referential checksum.

## Build and packaging details

Android: Temurin JDK 17.0.21+9, Gradle 8.11.1, AGP 8.9.2, Kotlin 2.1.20, SDK platform 35 / Build Tools 35.0.0; CameraX 1.4.2, Activity 1.10.1 and ZXing core 3.5.4. Runtime dependency listing is retained with the source verification evidence. Lint warnings include the deliberate landscape orientation, strict custom X509 pin verifier, backup configuration, launcher metadata, the programmatic custom-view constructor, optional KTX suggestions and localization. No lint errors are suppressed.

Windows: .NET SDK 10.0.403, self-contained runtime 10.0.14, Receiver/Transport 0.3.0, existing Host/Core 0.1.0, Nefarius.ViGEm.Client 1.21.256 and QRCoder 1.8.1. Packages are pinned and restore lock files are included. The signed installed driver is reused; no driver is bundled or installed.

The receiver publish directory supplies the complete WPF runtime. Host-specific files and its unique client dependency are added. The console Host's differing **WindowsBase.dll facade is intentionally not copied over the WPF implementation**; all other shared files must match byte-for-byte. New packaging script records this rule. Windows TLS certificate import uses temporary UserKeySet storage to avoid Schannel's unsupported ephemeral-key path; Linux loopback uses EphemeralKeySet. This Windows-specific branch was compiled/reviewed against Microsoft documentation, not executed on native Windows here.

The optional actual-pipe check was attempted and failed due to the build host's AF_UNIX denial. The standard network suite was then run without that optional argument and all 29 tests passed. Do not describe the new host bridge or Windows CI as runtime-qualified based on compilation or these fake-output tests.

## Limits

This is the first integrated phone-to-PC build. Real Android Wi-Fi binding, camera decoding from this monitor, physical sensor sign/timing, native layout/lifecycle, Windows TLS/pipe/driver execution and LFS input from this new receiver still require observation during normal use. Prior user-confirmed PC controller/LFS behavior remains valid evidence for that original setup. No latency distribution, battery benchmark, zero-lag guarantee, abrupt driver-crash cleanup result or production backend qualification is claimed.

The receiver is designed to release stale input and require deliberate Resume; real scheduling and driver behavior under hardware load are not established by deterministic tests. Reconnect credentials and certificate identity are process-scoped; persistent pairing is deferred. LFS's shared DirectInput pedal axis remains combined; this release does not establish independent simultaneous pedals there. Button actions and reliable shift pulses are deferred.

Build/network test logs, JVM XML, lint XML, APK validation and runtime dependency evidence are under `verification/wifi-0.3.0` in the source checkpoint. Historical 0.2.0 verification is retained separately. Do not restart old PC diagnostic sequences without a new concrete fault.
