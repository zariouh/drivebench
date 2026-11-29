# Independent pedal vibration — Android Preview0.3.12

The user confirmed the0.3.11 vibration works, but wanted to leave the phone's Interactive haptics setting off so keyboard/navigation feedback remains quiet. They approved separating DriveBench's game vibration from that touch-feedback setting.

Install Android Preview0.3.12/versionCode15 over Preview. Keep Windows Receiver/Host/Core0.3.10. In DriveBench Settings, **Pedal vibration** defaults ON and is saved immediately when changed. It controls only the neutral notch; it does not change steering, pedals, network output or safety behavior. Switching it off invalidates pending feedback. Switching it back on is silent until a new eligible crossing.

## Changes

- Removed the explicit HAPTIC_FEEDBACK_ENABLED check in the motor worker.
- API33+ requests use VibrationAttributes.USAGE_MEDIA; API26–32 use AudioAttributes.USAGE_GAME. This is a foreground game-control detent, independent of ordinary keyboard/navigation click feedback.
- The notch no longer depends on the View's generic haptic-feedback-enabled flag; its own saved switch is authoritative. Focus, visibility, touch ownership and background/cancel guards remain.
- Added a simple Pedal vibration switch, not a new settings screen or strength interface.

No Android system setting is written or automatically enabled. The app uses its existing normal VIBRATE permission; no privileged bypass flags, alarm/notification classification or new permission is used. Android's overall/media vibration, battery/foreground and firmware policies still apply. A ROM may couple these controls differently, so the Interactive-haptics-OFF result must be verified on the user's crDroid phone.

The existing15ms pulse, amplitude48 where supported,1dp rearm margin,60ms cooldown,40ms stale-work limit, off-thread hardware calls and silent lift/cancellation are retained. HapticPulseQueue, the edge detector, actual pedal calculations, touch dispatcher, steering/gyro, calibration, networking/receiver and every connection threshold are unchanged. The lifecycle observer only gains its own enabled flag.

## Phone check

1. Leave the phone's Interactive haptics OFF.
2. In DriveBench Settings, leave Pedal vibration ON; close Settings and Resume as usual.
3. Repeat throttle → neutral → brake → neutral → throttle with the pedal thumb held down.
4. Turn Pedal vibration OFF and confirm the notch is silent, then ON again. Keyboard/navigation haptics should stay controlled by the phone setting.

If the notch remains silent with Interactive haptics off, retain the report and check whether the ROM's master/media vibration control is also disabled. This build does not force those controls on.

## Cached development tools

The previous workspace's tool cache was not retained by the runtime. Existing locations were checked first, then the pinned SDK35/JDK17/Gradle8.11.1/dependencies were restored. Reusable Python build/cache scripts are now included in tools/android-cache/ so future agents do not need to recreate them.

The persistent-per-runtime default is ~/.cache/drivebench-android. DRIVEBENCH_ANDROID_CACHE can select another existing cache. Check the workspace build-tools/drivebench-android-cache.json before setup. setup.py reuses installed pinned components; prefetch.py caches official Maven artifacts and genuine404metadata misses; build.py shares GRADLE_USER_HOME and supports --offline. SDKs, caches and the private Preview key stay outside source exports. Runtime retention remains best effort, not a guarantee of permanent cache storage.

These cache helpers target the Linux Codex environment. Other hosts can use the standard Gradle wrapper.

Example from the source root, with Python/JDK prerequisites and the separate signing key configured via DRIVEBENCH_PREVIEW_KEYSTORE:

```sh
python3 tools/android-cache/setup.py
python3 tools/android-cache/prefetch.py
python3 tools/android-cache/build.py --offline :app:testDebugUnitTest :app:lintDebug :app:assembleDebug
```

If dependency metadata has not yet been restored, use build.py without --offline once, then reuse the cache. Do not delete and redownload valid tools on routine app changes. See GAME_VIBRATION_0312_BUILD_VERIFICATION.md for actual build/cache results.

## Android references

- https://developer.android.com/reference/android/os/VibrationAttributes
- https://developer.android.com/reference/android/media/AudioAttributes
- https://android.googlesource.com/platform/frameworks/base/+/46de7bfccac1ad469c3f59d53e863fa3a2cbac65/services/core/java/com/android/server/vibrator/VibrationSettings.java
