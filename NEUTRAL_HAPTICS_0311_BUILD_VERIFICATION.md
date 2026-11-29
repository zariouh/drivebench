# Neutral haptics Android0.3.11 — build verification

**Qualified build:** Android Preview0.3.11/versionCode14, package com.drivebench.controller.preview. Keep Windows Receiver/Host/Core0.3.10. Physical vibration feel remains pending.

## Results

- Gradle testDebugUnitTest/lintDebug/assembleDebug: **BUILD SUCCESSFUL** (Gradle24s; launcher25.1s,53tasks:5executed/48up-to-date after implementation runs).
- **131JVMtests /15suites /0failures /0errors /0skipped.** Existing104tests plus27haptic tests (12edge-detector,9queue,6lifecycle/integration). Repeated development runs are not added to this unique test count.
- Lint: **0errors /15existingwarnings**; exact ID/severity/message multiset matches0.3.10. Existing scanner deprecation/Camera stripping notices remain.
- Existing756Lab geometry reference cases and bounded/exclusive pedal checks still pass. Calculation text unchanged; mapper only exposes the existing band constant internally.
- Same Preview v2signer; package/name/code/API26/target35/VIBRATE permission, ZIP CRC and new haptic classes in DEX verified.
-601baselinefiles byte-identical outside the allowed feature/version/manifest changes and prepended project records. Existing touch event routing is identical; MainActivity normal control logic matches after removing the four haptic-only cancellation calls. ControlEngine, TouchInputDispatcher, calibration, source publication, Android networking, every PC source/test and all thresholds are untouched.

## Behavior checks

| Area | Coverage |
| --- | --- |
| Requested edges |20complete four-phase cycles under one contact, only active→neutral pulses. Neutral-exit/held neutral/held active silent. |
| Jitter and timing |1dp rearm, edge jitter over multiple cooldowns, exact60ms cooldown boundary, suppressed edges consumed with no later burst. |
| Fast transitions |Whole-band overshoots yield one pulse; never change pedal values or add a timed neutral frame. |
| Lifecycle |Ordinary UP/CANCEL/OUTSIDE, focus, Stop/mode/reset, same-ID new streams, stale events and render-only reads remain silent. Queued notch discarded before worker execution on lift/cancel. |
| Nonblocking output |100requests coalesce to one; stalled hardware cannot block requests/invalidation/close; no motor callback runs inline. Expired/future-dated or invalidated jobs drop. |
| Failure recovery |Rejected/throwing scheduler posts and throwing hardware sink do not propagate to controls. Tokens rechecked after a hypothetical settings query. |
| Value isolation |1000position samples preserve exact steering/throttle/brake/contact/reset values while generating haptic edges. Existing regression suites remain intact. |

## Local Android implementation

Requested15ms one-shot, low amplitude48/255 when hardware reports amplitude control, default amplitude otherwise. AndroidManager/Vibrator capability queries and all vibrate/cancel IPC execute on a dedicated HandlerThread. System touch feedback and API33+ touch VibrationAttributes respected; older APIs use sonification AudioAttributes. No motor/service/runtime support means silence. VIBRATE is normal manifest permission, not a runtime prompt. No new UI/settings/dependency is added.

A bounded coalescing mailbox drops requests older than40ms and uses contact/lifecycle generations. Controls are calculated before haptic observation; rendering cannot drive the edge detector. Haptic-only1dp rearm and60ms cooldown affect eligibility for feedback, never pedal response.

## APK

- File: drivebench-android-preview-0.3.11.apk
- Bytes: 4730484
- SHA256: 912eb9628a977e23bf2d14285c71a13df6c0fe34c4c2e02271b1aa488f06a50f
- Preview signer SHA256: dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c

## Cache and reproduction

**No tool or dependency downloads.** Reused the existing SDK35/build-tools35.0.0, JDK17.0.17, Gradle8.11.1, AGP8.9.2/Kotlin2.1.20 and dependency/transformation caches. The final build explicitly used --offline; cache-use.json records actual paths/versions and timing. Check the workspace build-tools/drivebench-android-cache.json before future setup. Preserve GRADLE_USER_HOME and the existing tool cache; runtime retention is best effort. Private signing key and development caches remain outside source exports.

With JDK17/SDK35 and the separate Preview signing key via DRIVEBENCH_PREVIEW_KEYSTORE, from android/:

```sh
./gradlew --offline --no-daemon :app:testDebugUnitTest :app:lintDebug :app:assembleDebug
```

Only use --offline with the recorded dependency cache available; otherwise restore missing artifacts through normal official repositories, reusing every valid cached component.

## Physical limits

Tests exercise the production detector, lifecycle bridge and asynchronous mailbox. They do not measure the actual Realme/crDroid motor waveform or execute native Android vibration/window dispatch, Windows/ViGEm or LFS. Phone testing is required to judge tactile strength/duration. Hardware may scale, ignore or quantize a15ms request. Existing Wi-Fi/Host problems are not claimed fixed. Original networking/safety rules, including200ms source hold and50ms touch-position freshness, remain unchanged.

Official API references: https://developer.android.com/develop/ui/views/haptics/haptics-apis ; https://developer.android.com/reference/android/os/Vibrator ; https://developer.android.com/reference/android/os/VibrationAttributes .
