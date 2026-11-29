# Adaptive 2D touch pedals — Android 0.3.9

Android Preview 0.3.9 (versionCode 12) adds Pedal Lab method B to the existing combined right-hand TOUCH pad. Use the existing Receiver/Host/Core 0.3.10 Windows installation. No PC update or protocol negotiation change is required for this Android-only change.

## Gesture

The initial finger-down position remains the anchor until that finger lifts. Slide upward for throttle; move inward (left) to fade throttle to zero, then apply brake; slide outward again to restore throttle at the current upward position. One pointer owns the pedal role throughout, including when it crosses the steering pad. The steering finger continues independently.

There is no touch throttle rearm latch, timed neutral dwell, automatic recentering, ramp or new boundary vibration. Throttle and brake never overlap. At the crossover both are zero; sampled events can pass across that exact coordinate without a transmitted zero frame. This is continuous geometric mapping, not a mandatory neutral pause. Existing finger-down haptic feedback is retained.

At the defaults, upward pressure starts after 5 dp and reaches full throttle at 120 dp. Inward movement fades throttle between 10 and 35 dp; brake begins beyond 35 dp and reaches full at 120 dp. Returning outward with the thumb still high intentionally restores the corresponding throttle immediately, matching Lab B.

## Calibration and compatibility

In TOUCH settings, Pedal travel (70–170 dp, default 120), Brake crossover (15–65 dp, default 35) and Pedal response (exponent 1.0–2.0, default 1.0) use separate new preference keys. Existing steering/gyro travel, gyro angle and inversion preferences are preserved. The old shared travel preference no longer sets TOUCH pedal sensitivity. Lab CSS pixel distances are treated as logical Android dp: numeric mapping matches, but physical thumb feel needs a phone trial.

GYRO mode retains its separate brake/throttle pads and existing throttle-neutral interlock. Steering math, Android event handling and pointer IDs, immutable publication cadence, source timestamps, wire encoding, receiver/Host/Core code and the 200 ms source hold are unchanged. Real UP/CANCEL, Stop, background/focus loss, manual generation changes and existing freshness/recovery guards retain their authority.

## Changed components

| Component | Change |
| --- | --- |
| AdaptivePedalMapper.kt | Pure Lab B mapping and immutable validated touch calibration. |
| ControlEngine.kt | Combined TOUCH pedals use the mapper; remove only their old neutral latch. Keep GYRO interlock. |
| InputPublication.kt | Render the remaining GYRO neutral interlock through its accessor. |
| MainActivity.kt | Separate persisted pedal calibration and updated control instructions. |
| ControllerView.kt | Outward-return guidance and actual braking contact color; touch event handler unchanged. |
| app/build.gradle.kts | Android 0.3.9 / code 12. No dependency changes. |
| Android JVM tests/resources | Lab reference vectors, continuous transitions, pointer/steering/cancel/recovery coverage. |

## Verification and physical acceptance

See ADAPTIVE_039_BUILD_VERIFICATION.md and verification/adaptive-0.3.9/ for build results, reference provenance, scope hashes and source diff.

After installing the APK over DriveBench Preview, select TOUCH mode, Resume once and keep both fingers down. Hold steering while sweeping throttle → brake → throttle repeatedly without lifting the pedal thumb. Check that lifting either finger affects only its control, and that Stop still releases everything. Compare the default settings with your Lab B preference, then tune pedal travel/crossover/response if needed.

This change does not address the known PC-hosted hotspot delivery disturbances or the separate unresolved Host progress fault. Use the second-phone hotspot configuration that previously gave smooth gameplay to assess the gesture independently. No phone, Windows/ViGEm or LFS physical execution was performed in the build environment.

## Restore

The earlier DriveBench-RestorePoint-2026-11-04-Android-0.3.8-PC-0.3.10.zip remains unchanged. To restore source, extract it into a separate clean directory. Android generally refuses an in-place downgrade from code 12 to code 11: restoring the older installed APK may require uninstalling Preview, which removes its app data and pairing/settings. The Windows 0.3.10 folder is unchanged by this gesture update.

The source export contains Android and PC projects, tests, verification and handoff history; it excludes build caches, generated binaries, machine-local configuration and the private Preview signing keystore. Rebuilding an update for the installed Preview identity still requires that separately stored key.
