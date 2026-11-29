# DriveBench Android 0.2.0 — build verification

**Date:** 31 October 2026. **Scope:** native landscape phone controls; offline preview. The PC/LFS setup is accepted as working by the user. No further PC diagnostic is requested as a prerequisite.

## Artifact

| Property | Verified value |
| --- | --- |
| File | drivebench-android-0.2.0.apk |
| Package | com.drivebench.controller |
| Version | 0.2.0, versionCode 2 |
| APK size | 892,267 bytes (about 0.85 MiB) |
| SHA-256 | `ed34cd266d0617b6b69d88366991a2ab0fe79302737d92abd017645d0b8d15ea` |
| Minimum / target Android | API 26 (Android 8.0) / API 35 (Android 15) |
| Requested Android permissions | None; no INTERNET permission or network implementation |
| Orientation | sensorLandscape: either landscape direction |
| Signing | Android development/debug certificate; APK Signature Scheme v2 verifies |
| Signing certificate SHA-256 | `1f10153263ca699c4a0f179eba5ff7cb131c05889d530401913ef47450c30bd6` |

A future development environment may generate a different debug signing key. Such builds cannot update this installation in place; uninstall the preview first, or establish durable private release signing before distributing ongoing releases. The key is not included in the source checkpoint.

## Executed checks

| Check | Actual result |
| --- | --- |
| `assembleDebug` | PASS: APK packaged |
| `testDebugUnitTest` | PASS: 7 tests, 0 failures, 0 errors, 0 skipped |
| `lintDebug` | PASS with 0 errors and 8 warnings |
| `apksigner verify --verbose --print-certs` | PASS: one development signer, v2 signature valid |
| `aapt2 dump badging` | PASS: package/version/minimum/target/landscape metadata matches configuration |
| `aapt2 dump permissions` | PASS: no requested Android permissions |
| ZIP CRC / required content | PASS: no corrupt entry; classes.dex and bundled Kotlin license/notice present |

The final build completed successfully in 45 seconds, with 49 actionable Gradle tasks (22 executed, 27 up-to-date). The toolchain is Temurin JDK 17.0.21+9, Gradle 8.11.1, AGP 8.9.2, Kotlin 2.1.20, SDK platform 35 and Build Tools 35.0.0. Gradle's distribution SHA-256 is pinned in the wrapper configuration. Environment-specific proxy and SDK paths were used only on the build host and are excluded from the source distribution.

The seven deterministic JVM checks:

- `nonfiniteInputIsReleasedAndAxesStayBounded`
- `staleGyroRequiresExplicitCenterAgain`
- `pointersKeepTheirRolesAndReleaseIndependently`
- `gyroBrakeDoesNotRestoreOldHeldThrottle`
- `stoppingChangingModeAndCancellingClearHeldState`
- `gyroUsesRelativeGripAndEquivalentQuaternionSigns`
- `brakeRequiresNeutralBeforeThrottleCanReturn`

They exercise pointer-role ownership and independent releases, neutral re-arming after braking, stop/mode/cancel resets, gyro brake/throttle priority, invalid-input bounds, relative quaternion equivalence and sample freshness/calibration. These are input-engine checks, not physical touchscreen or sensor observations.

## Remaining lint warnings

- Requested landscape orientation may letterbox on other form factors; landscape is an explicit product requirement for this phone prototype.
- Backup/data-extraction configuration can be made more explicit on newer Android versions. This app disables backup and stores only control preferences.
- The API-26 launcher-resource qualifier is redundant; the adaptive icon lacks a separate monochrome layer.
- The programmatically created custom view has no layout-editor/XML constructor.
- Three warning locations concern English strings/formatting in code. Localization remains pending.

No lint errors were suppressed. The API-26 navigation-style compatibility issue and a Typeface style constant were corrected before the final build. Draw-time rectangle/font allocations identified during implementation were reduced with reusable objects.

## What the APK implements

- Broad floating left-thumb touch steering; a right-thumb up-throttle / inward-brake pad.
- Relative gyro steering with explicit Center, left brake and right throttle slide pads.
- Thumb travel, full-steering angle and inversion preferences; local percentage readouts.
- Stable pointer IDs, cancellation/release clearing, Stop/Resume and brake-priority neutral re-arming.
- Rotation-vector sensor capture only in gyro mode, foreground lifecycle cleanup, latest-sample consumption and a 100 ms freshness reset.

## Limits and next milestone

No phone or Android emulator was available for this build. Physical installation, native rendering, finger ergonomics, both landscape orientations, gyro sign/availability on crDroid, and actual lifecycle behavior have not been observed. Source-level handling and JVM checks do not establish those results. There is no measured input-latency, battery or network claim.

**This APK does not connect to the Windows receiver or drive LFS yet.** The next implementation is authenticated Wi-Fi pairing and input transport, using the user's already working PC controller baseline. No new virtual driver or Windows diagnostic is needed to install the phone preview. The included GitHub Actions workflow is prepared for future use; no repository upload or remote Actions execution has occurred.

Build/test/lint/signature evidence is retained under `verification/android-0.2.0` in the source checkpoint. Installation and control instructions are in `android/README.md`.
