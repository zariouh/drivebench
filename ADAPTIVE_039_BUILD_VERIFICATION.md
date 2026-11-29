# Adaptive 2D Android 0.3.9 — build verification

**Qualified build:** Android Preview 0.3.9 / versionCode12, package com.drivebench.controller.preview. Existing Windows Receiver/Host/Core0.3.10 remains compatible and unchanged. Phone/game physical acceptance is pending.

## Checks

- Gradle testDebugUnitTest, lintDebug and assembleDebug: final consolidated invocation **BUILD SUCCESSFUL** (43seconds,53tasks;5executed/48up-to-date after initial full compilation).
- **84 Android JVM tests,11suites,0failures,0errors,0skipped.** The initial invocation executed the tests; final invocation reused those successful results. XML retained. This includes the prior72tests with2updatedTOUCH expectations and12additional tests.
- Lab B geometry: **540 independent reference vectors**,4calibrations, maximum allowed absolute Float tolerance0.00003. Portable generator reads only the original Lab math; original HTML hash 24a7e07eb7f5c07bf4248d55ff1b311c2ff31b089bb403fe7f95e4abf8c0c1e6.
- Bounds/exclusivity grid:146,523positions across3calibrations. UP/CANCEL, fixed pointer/anchor sweeps, separate steering calibration, render-read purity, manual arm/Stop and brake-to-throttle during recovery covered.
- Lint: **0errors,15warnings**, identical issue IDs/severities/messages to the previous0.3.8 build. Existing scanner permission API deprecation and Camera native-library strip notices remain; no new lint issue.
- APK CRC, manifest package/code/name, minimum API26/target35 and presence of mapper/calibration in DEX verified.
- APK v2signature verifies and matches the existing Preview signer SHA256: dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c.
- Scope hashes verify unchanged PC source/tests and unchanged Android transport/session/safety files. Touch event handler, input pulse and GYRO output body match baseline byte-for-byte. Steering expression and existing travel preference preserved. No PC rebuild or repeated PC test run was needed for this Android-only change; historical network/Core results are not counted as new checks.

## Package

- File: drivebench-android-preview-0.3.9.apk
- Bytes: 4592791
- SHA256: 9c1010aaf4aa9a8e21f8b675d8802ad25a19d3bda557724bb5d9b43b1c12ee94

## Build environment and reproduction

JDK17.0.17, Gradle8.11.1, Android Gradle Plugin8.9.2, Kotlin2.1.20, AndroidSDK35/build-tools35.0.0. Production dependency declarations are unchanged. The build used an environment-only loopback Maven relay to official Google/Maven repositories; this is not an app or source dependency.

From android/ with JDK17, SDK35 and the separate Preview signing key configured via DRIVEBENCH_PREVIEW_KEYSTORE:

```sh
./gradlew --no-daemon :app:testDebugUnitTest :app:lintDebug :app:assembleDebug
```

Regenerate geometry vectors with `node verification/adaptive-0.3.9/generate-reference.js` from the project root, then run the suite. The unmodified Lab file and provenance are retained beside the generator. Initial full-build log is partial; completed final-build log, test XML, lint reports, APK signature/badging, scope hashes and patch are retained here.

## Limits

No real Android touch dispatch, phone layout, Windows/ViGEm or LFS execution occurred here. Numeric Lab matching does not prove identical physical thumb feel (CSS pixels versus Android dp). Test the same-contact return and existing Stop on the phone. No new neutral haptics/ramp were added. Known PC-hosted hotspot interruptions and the separate unresolved Host progress fault are outside this gesture change. The200ms source hold and all existing safety/freshness/Stop rules are retained.
