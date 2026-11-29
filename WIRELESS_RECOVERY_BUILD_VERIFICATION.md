# Wireless recovery candidate — build verification, 1 November 2026

Matched **Android Preview0.3.5/code8 + Receiver0.3.7**. This record covers build-host checks. It does not claim native phone/Windows/driver/game qualification.

| Check | Result |
| --- | --- |
| Network/receiver tests | 102 passed; actual Admission, TLS/UDP, ReceiveWorker and HostConnection + Core lease over real loopback duplex stream |
| Android JVM tests | 61 passed, zero failures/errors |
| Independent Core checks | 21 passed; original expired-epoch latch/source100ms boundary unchanged |
| Windows x64 self-contained publish | Passed, zero compiler errors/warnings |
| Android compile / debug APK / lint | Passed; lint 0 errors, 15 warnings |
| Preview signer | Same certificate as installed0.3.4, APK v2 verified |
| APK identity | com.drivebench.controller.preview, version0.3.5/code8 |
| Package integrity | Both ZIP/APK CRC checked; Windows manifest covers all payload files |
| Host/Core | Byte-identical to baseline0.3.6 package, unchanged independent lease |
| Tested Transport DLL vs package | Byte-identical |
| Runtime/backend shared files | Identical to0.3.6; only six Receiver/Transport application outputs changed, plus current documentation/manifest |

APK: 4,696,016 bytes; SHA256 `f03514e8e5ee8711cb4c3f202ff884c77b3295e4ea3dd8a171a21cc1a749334f`.  
Windows ZIP: 426 files; 63,628,475 bytes; SHA256 `361ede3eb371059e21c56b5cae56604b78c80b55f7d29f2646fc0eb5183ad8e3`.  
Signer SHA256: `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`.

The tests cover recoverable silence, immediate neutral source expiry, fresh post-challenge source admission, Host-neutral gating/new Host epochs, rejected cached/old/replayed/future data, bounded recovery and flap budgets, explicit Stop/cancel/focus/background/mode changes, late grants and invalid prepared sends, finger-up while recovering, old-peer rejection without consuming pairing, blocked reverse feedback, frozen input ownership versus independent immutable render snapshots, conservative motion time conversion, neutral-proof rejection and independent source-lease enforcement. Source authentication is exercised through the live packet decoder/HMAC loopback, while deterministic Admission fixtures assume already authenticated fields.

Recorded gap magnitudes55/72/83/95/108/131/149/168/200ms are replayed under explicit test clock bounds. This is scheduling/adversarial timing validation, not independent reconstruction/authentication of every user capture. Recovery300ms and500ms healthy hysteresis are bounded prototype policy choices, while original active-source100ms and age checks remain intact.

Build tools: .NET SDK10.0.403/runtime10.0.14, JDK17, Gradle8.11.1, AGP8.9.2, Kotlin2.1.20, compile/targetSDK35/build-tools35.0.0/minSDK26. Build-host Gradle cache/toolchain/trust-store restoration failures were resolved before the successful final build; TLS verification was retained. No dependencies were upgraded for this change. Runtime distributions, signing keys, build caches and APK/EXE/DLL outputs are excluded from the source checkpoint.

Raw successful build/test/lint/signature/package evidence is in `verification/wireless-recovery/`. Code changes and immutable-render tests are included. The source checkpoint is re-created with a complete SHA256 manifest and CRC validation after final documentation; its own digest is kept externally to avoid a self-referential hash.

Still pending: an actual phone SurfaceView/system-trace assessment, native Windows named-pipe/ViGEm/XInput/game execution and ten-minute ordinary-Wi-Fi acceptance. The loopback duplex Host bridge is not misreported as native named-pipe or real-driver execution. Brief neutral dips remain unavoidable during an absence longer than100ms; long/hard/unstable failures intentionally remain latched.
