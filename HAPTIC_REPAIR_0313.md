# Vibration compatibility repair — Android0.3.13

The user confirms0.3.11 vibration works with Interactive haptics enabled, but0.3.12 is silent with that setting either ON or OFF. The0.3.12 change to game/media usage is the leading regression suspect, not a confirmed diagnosis of the phone's internal settings. Android applies different settings to touch, media and physical-emulation requests. No native failure code or actual intensity values were available from the old build because the backend hid request errors and permanently nulled its motor after one runtime exception.

Android Preview0.3.13/versionCode16 retains PC Receiver/Host/Core0.3.10 and the existing Pedal vibration preference. Install over Preview; pairing/calibration remain.

## Compatibility policy

- If system touch feedback is enabled and its intensity is not explicitly zero, use the same touch output category as the user-confirmed0.3.11 path. Media intensity does not select or block this app-side route.
- If touch feedback is off, API33+ selects PHYSICAL_EMULATION for the virtual pedal detent rather than the failed media category. Android maps this to hardware-feedback policy separately from ordinary touch feedback. Whether the user's ROM permits it still needs a phone test.
- API26–32 keeps the known touch route when enabled; its independent fallback remains the legacy game/audio category because the public vibration-attributes overload is unavailable there.
- One request calls only one category. There is no blind multi-route retry that could double-pulse. No alarm/notification/accessibility classification, privileged bypass or system-setting write is used.
- Master/hardware vibration policy can still suppress output. This build cannot force a motor response against OS policy.

The existing15ms effect/amplitude48, detector/rearm/cooldown, coalescing40ms stale gate, pedal values, pointer ownership, steering/gyro, publication/network and all safety thresholds are unchanged.

## Failure handling and local test

A failed vibration API request now records its exception type and permits the next request to retry, instead of disabling vibration for the rest of the view's lifetime. Motor-setup failures can be retried when the app regains focus or the user requests a test. Normal preference reads and setup/requests remain on the dedicated worker; system settings are cached at initialization/focus changes, not read on every gesture pulse.

Settings now has **Test pedal vibration** and selectable local status. This test needs no PC connection. It requests one15ms pulse through the same selected backend, independent of the gesture detector. The status shows motor availability, selected route, API-return count, queued count, bounded error types and available numeric system vibration settings (-1 means default). Test work has a cancellation token and is cancelled by disable/background/dialog dismissal. Only one manual test can be pending.

The Android vibration call returns no motor-playback acknowledgement. A status saying the request returned is deliberately not labelled as successful vibration. If the phone is silent, long-press/copy that status to distinguish unavailable hardware/API errors/route settings from gesture detection.

## Physical acceptance

1. Leave DriveBench Pedal vibration ON. With Interactive haptics ON, tap Test pedal vibration. Status should select System touch, matching the previous working category.
2. With Interactive haptics OFF, return to Settings and test again. On Android15, status should select Physical detent. Check the normal pedal notch too.
3. If either test is silent, copy the displayed status. It reports requests and settings, not proof of motor movement.

No phone vibration or native Android framework dispatch was executed in this build environment. The repair restores a known software route and supplies concrete diagnostics; successful independent vibration on crDroid must not be claimed until physically confirmed. The positive0.3.11 reference and all previous exports are preserved.

## References

- https://developer.android.com/reference/android/os/VibrationAttributes
- https://android.googlesource.com/platform/frameworks/base/+/45001c1b29e22c7a4ba4e06e3048fa1c9d5bebe5/services/core/java/com/android/server/vibrator/VibrationSettings.java

See HAPTIC_REPAIR_0313_BUILD_VERIFICATION.md and verification/haptic-repair-0.3.13/ for actual test/build/signature/scope evidence. Existing shared Android caches and tools/android-cache/ were reused offline.
