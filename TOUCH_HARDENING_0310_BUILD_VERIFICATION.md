# Android 0.3.10 touch hardening — build verification

**Qualified build:** DriveBench Preview0.3.10/versionCode13, package com.drivebench.controller.preview. Existing Windows Receiver/Host/Core0.3.10 retained. The user reported being happy with the0.3.9 gesture; physical acceptance of this hardening revision is pending.

## Results

- Gradle testDebugUnitTest, lintDebug and assembleDebug: **BUILD SUCCESSFUL**,53/53tasks executed (11m45s including fresh dependency restoration).
- **104 Android JVM tests,12suites,0failures,0errors,0skipped.** This includes the existing84 plus20focused additions (17event-routing and3neutral-band tests). An independent JVM run also passed104; it is the same test set and is not counted twice.
- **756 independent reference cases** from the unmodified Lab B geometry, called at throttle crossover−2dp and brake crossover+2dp, including both band edges and4calibrations; Float tolerance0.00003. Original Lab SHA25624a7e07eb7f5c07bf4248d55ff1b311c2ff31b089bb403fe7f95e4abf8c0c1e6.
- Lint: **0errors,15warnings**; IDs, severities and messages exactly match the0.3.9 report. Existing scanner deprecation and Camera-library stripping notices remain.
- APK v2signature verifies with the same Preview certificate. Package/code/name/API26/target35, ZIP CRC and new dispatcher/mapper presence in DEX verified.
- **572 baseline files** verified byte-identical outside the allowed code/test/version changes and prepended handoff records. This includes all PC code/tests, Android network/session/publication, ControlEngine, steering/GYRO math, MainActivity settings and historical verification. View render/surface/resize section also matches. No network/receiver/connection-threshold changes and no new dependency.

## Focused coverage

| Requirement | Evidence |
| --- | --- |
| Simultaneous thumbs; stable IDs | Both acquisition orders, reordered pointer arrays, separate IDs/anchors and pad crossing. |
| Lift either thumb independently | Each pointer-up consumes the surviving thumb's latest coordinates and keeps its anchor/output. |
| All touch lifecycle actions | DOWN/POINTER_DOWN/MOVE/POINTER_UP/UP/CANCEL/OUTSIDE through the production dispatcher. Root stream resync, final-UP purge and empty CANCEL covered. |
| No reassignment or stuck pedals | Ignored third finger, ID reuse only on a new DOWN, missing/nonfinite pointer, stale DOWN/MOVE/POINTER_DOWN and stale releases. |
| Stop and existing gyro behavior | Queued moves after Stop/Resume cannot resurrect old input; GYRO throttle-neutral interlock retained. |
| Neutral stability | ±1.9dp oscillations stay zero; exact33/37dp default edges, continuous small output outside, monotonic sweeps and146,523bounded/exclusive grid positions. |
| Immediate response | 200alternating full throttle/brake events with reordered arrays preserve steering/anchors and apply each target immediately. No temporal filter or dwell. |

## APK

- Filename: drivebench-android-preview-0.3.10.apk
- Bytes: 4592791
- SHA256: 30cbf35b1ac778d7e494d12fc35f129923e9d2b7f84cee645ade930889ba5880
- Preview signer SHA256: dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c

Install over the existing Preview app; keep the current PC0.3.10 folder. Existing travel/crossover/curve preferences and pairing remain. The new band is spatial, not a delay: default crossover35dp is neutral33–37dp, full travel remains120dp. Prior0.3.9 APK/source and0.3.8 restore point are preserved.

## Reproduction and limits

JDK17.0.17, Gradle8.11.1, AGP8.9.2, Kotlin2.1.20, AndroidSDK35/build-tools35.0.0. Environment-only Maven relay used for access to official Google/Maven dependencies; it is not part of app/source dependencies. Configure SDK and the separate Preview key via DRIVEBENCH_PREVIEW_KEYSTORE, then from android/:

```sh
./gradlew --no-daemon :app:testDebugUnitTest :app:lintDebug :app:assembleDebug
```

From the source root, regenerate the reference with `node verification/touch-hardening-0.3.10/generate-reference.js`. Logs, test XML, lint, scope hashes/diff, reference provenance and APK verification are retained beside this report's evidence.

JVM event tests exercise the same production dispatcher used by ControllerView, with realistic pointer-ID/index sequences. They do not execute native Android MotionEvent dispatch, hardware touch noise, window cancellation, Windows/ViGEm or LFS. The Android adapter was reviewed and compiled; phone/game validation remains necessary. No underlying Wi-Fi/Host fault is claimed fixed. Connection safety thresholds, including the200ms source hold and50ms position-age guard, remain unchanged.
