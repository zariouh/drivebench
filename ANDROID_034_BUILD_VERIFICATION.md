# Android Preview 0.3.4 — build and verification record

**Date:** 1 November 2026, Africa/Casablanca. **User request:** implement the fixes and measurements from the preceding pause study. **Compatible PC:** delivered Receiver 0.3.4, unchanged.

## Final implementation

SessionCoordinator is a pure Kotlin production component used directly by PhoneLink. It owns command IDs, PC state, release proof, arm generation and local driving intent under one lock, with no network/UI I/O under that lock. The previous separately published ACK view / later cleanup path is removed. MainActivity reads the complete state. Socket reads/writes remain outside the coordinator lock; an already in-flight UDP send is not claimed cancellable, and the existing receiver lease/epoch policy remains authoritative.

Resume requires an unarmed acknowledged state and a fresh authenticated neutral-probe echo for that epoch. A bounded map of 128 transmitted plans records original phone send times. Repeated echoes, wrong epochs and probes more than 100 ms old cannot renew the proof. An arm grant increments the contact generation; active input waits for a matching fresh snapshot, with a 50 ms bounded wait. Real stale UI/sensors, feedback loss, focus/background and cancellation still stop input. Pending control acknowledgement is bounded to two seconds; stale or unissued ACK commands/epochs are rejected and connection failure releases the session.

LinkTiming stores bounded counters and six pause snapshots rather than per-frame file output. It reports application-level sender/feedback gaps, send cost, UI-at-wake age, generation, explicit disabled state, phone-clock echo elapsed time and same-PC-clock receive-to-feedback-send residence. Last-packet measurements cannot isolate a missing packet's radio path; the report does not claim they do.

ScopedWifiLease is JVM-tested; WifiLatency adapts it to Android WifiManager. The request is API29+, foreground+connected only, non-reference-counted and released on background/disconnect/destroy. Obsolete session callbacks recompute current connection ownership. Runtime failures are reported without failing local pairing. New manifest permission is WAKE_LOCK for WifiLock; no CPU wake lock, background service or INTERNET validation dependency. Hardware/HAL/firmware effectiveness remains unverified.

## Completed checks

| Check | Result |
| --- | --- |
| Compiled JVM tests | **49 passed, 0 failures/errors**: prior31 plus14 coordinator cases and4 timing/Wi-Fi lease cases |
| Ordering regressions | quick Resume against armed view denied; old disarm ACK cannot clear newer Resume; cancellation survives late grants; one coherent pending request; 150 competing-thread iterations |
| Proof/freshness | echoed neutral belongs to current epoch and original send is fresh; stale/repeated echoes denied; old contacts/generation never reused; missing matching frame stops after50ms; pending ACK bounded |
| Health/diagnostics | original UI/gyro/feedback limits remain; focus/background get explicit reason; first cause preserved; bounded counters and two clock domains tested separately |
| Wire compatibility | unchanged 88-byte input /80-byte feedback; existing independent Python/C# golden vectors pass in Kotlin; stopped/unarmed frames neutral; wrong keys/session/modification rejected |
| Wi-Fi ownership | foreground+connected acquisition, idempotence, release/background/disconnect/destroy, unsupported/exception request, stale notifications recompute current state |
| APK assembly | PASS, debug Preview variant, final combined Gradle exit0 |
| Lint | **0 errors /15 warnings**, no new suppression of errors |
| APK identity | com.drivebench.controller.preview, version0.3.4/code7, min26/target35; label DriveBench Preview |
| APK signature | apksigner verification PASS, APK v2 signature, same installed Preview development certificate |
| PC sources | 37 PC source/build files byte-identical to preceding checkpoint; no new Windows binary or native PC run claimed |

Certificate SHA-256: `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`.

APK: **drivebench-android-preview-0.3.4.apk**, **4,669,841 bytes**, SHA-256 **8797a16a61833299e58d8120e759a1236e81d29344ead9188495d473fbd42459**.

The historical source-level model now targets archived Android0.3.3 before-sources and still produces both problematic orderings. It is kept distinct from the compiled production-coordinator tests. No claim is made that all new tests can run unchanged against a version that had no coordinator.

## Toolchain and resolved build-host issues

Temurin JDK17.0.21+9, Gradle8.11.1, AGP8.9.2, Kotlin2.1.20, official base API35 revision2 and Build Tools35.0.0. Gradle/JDK SHA-256 and SDK archive checksums were verified against official sources; metadata retained.

The earlier Android toolchain had been pruned, so it was restored locally. Initial plugin resolution failed until task-local Java trust/proxy configuration was corrected for the current execution environment; the proxy port changes between tool sessions. The first downloaded platform archive was an extension variant and was replaced with official base35 revision2 before the final build. An initial unit-test Int/Long literal compilation error was corrected. The final combined test/assembly/lint run exited0 with49 passing XML results. These earlier failures are retained as resolved evidence, not passing checks.

Lint warnings concern the existing custom certificate-pin trust manager, backup metadata, fixed landscape orientation, monochrome launcher asset, programmatic custom view, localization/KTX suggestions and obsolete SDK check. No lint error was ignored to make this build pass.

The provided GitHub Android workflow's artifact name is updated. No repository/push/Actions run exists. CI without a securely configured matching private signing key uses a different debug identity and is not claimed to update this installation. The delivered APK was built with the saved Preview key; the private key stays outside source.

## Physical-test limits and remaining issue

No phone/emulator/native Android framework or Windows/driver/game session ran in the build environment. JVM tests exercise production state/wire/timing/lease components, not Choreographer, Android focus callbacks, actual sockets bound to Android Network, WifiManager/HAL behavior or battery consumption. The scoped request may improve latency where implemented; it does not guarantee that the 99ms/166ms physical gaps disappear. Actual APK update and driving behavior require the user's run.

The PC receiver still does not emit a version field; the phone reports that explicitly. Full per-boundary PC scheduling/arrival attribution is not added to a new PC binary here; existing PC timing reasons and feedback receive/send timestamps are reused. If genuine gaps remain, the new phone timing snapshots guide the next targeted investigation.

Evidence directory **verification/android-0.3.4** contains final build log, seven JVM XML result files, lint XML, signed APK identity validation, download validation, production source digests, unchanged-PC comparison and before-source snapshots. APK and toolchain binaries/private keys/build caches are excluded from the source checkpoint.

Official API references consulted for the native adapter:

- https://developer.android.com/reference/android/net/wifi/WifiManager#WIFI_MODE_FULL_LOW_LATENCY
- https://developer.android.com/reference/android/net/wifi/WifiManager.WifiLock
