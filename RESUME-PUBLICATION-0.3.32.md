# DriveBench Preview 0.3.32 Resume verification

Android Preview 0.3.32, version code 35, for Windows Receiver 0.3.14 and Output Host 0.3.15. The Preview application ID is `com.drivebench.controller.preview`.

## Evidence and cause

The receiver reported one Stop at **17:02:03.417 UTC** on 11 November 2026, with `armed=False`, `recovering=False`, `drop=Stop`, and epoch 3. There were zero queue overflows and zero recovery suspensions or completions. The two watchdog replacements were before pairing at 16:47:25 UTC. The host stayed installed through the Stop. The supplied Android report records one Stop and a maximum 198 ms feedback gap across the session. It does not timestamp the visible flicker, indicate whether the longest gap fell inside the paused period, or correlate proof expiry with individual frames. [Receiver timing log](https://chatgpt.com/library?file_id=libfile_5e4dfa40afbc8191818f2d04076c0728&account_id=personal) · [Host log](https://chatgpt.com/library?file_id=libfile_1e2d5441757481919909ef98622e1a7a&account_id=personal)

**Confirmed software defect.** On 0.3.31, every ACK wrote a volatile `LinkView` with `neutralConfirmed=false`. The same ACK handler then called `refreshNeutral` and could immediately publish `true`. The coordinator's monitor serializes writers. `PhoneLink.view` and the UI read the volatile field without taking that monitor, so they could observe the first write. In a headless reproduction with a fixed, continuously fresh proof and 250,000 identical ACKs, the original reader observed **1,284,946 false snapshots in 4,369,299 reads**. The final candidate observed **zero in 9,668,828 reads** under the same 250,000 ACK workload. These counts demonstrate the race and its removal under concurrent observation. They do not estimate the rate at which a physical screen displays it.

**Genuine expiry.** After the release ACK, the phone tracks an authenticated echo of a registered unarmed UDP plan from the same epoch. Stop and Suspend plans, stale or repeated echo sequences, and feedback marked armed or rejected cannot supply the proof. Its age is measured from the original Android sender monotonic timestamp recorded for the echoed sequence. The acceptance and use window is inclusive from 0 through 100,000 µs. ACKs may establish release or invalidate a proof by advancing the epoch. They cannot renew the proof. Authenticated feedback receipt also has a separate 150 ms liveness check for Resume. A 198 ms gap during a paused epoch can outlast both deadlines. A newly received message with a duplicate or ineligible echo can restore the feedback liveness indicator while neutral proof remains expired. The production regression exercises this exact pattern and requires a fresh eligible echo before Resume can work again.

**Cockpit behavior.** The 100 ms cockpit refresh previously sampled `LinkView` and feedback freshness separately. `ConnectionPolicy` gave the paused HUD either Tap Resume, Waiting for neutral, or Waiting for PC. The action is a fixed 48 dp slot while connected. Waiting disables the button and changes opacity to 0.45 and its accessibility description. The original renderer also reset the same Resume drawable and tint when transitioning to or from Waiting. Higher-priority recovery, link failure, motion sensor and throttle safety notices stay ahead of the pause message. Sampling phase can hide or reveal a short transition. The action rechecks safety when tapped.

## Exact Android changes

| File | Change |
| --- | --- |
| `SessionCoordinator.kt` | Computes the candidate ACK's neutral eligibility against the candidate epoch and armed flag before one volatile commit. Publishes view, original proof timestamp and authenticated feedback receipt together. Reuses an equal `LinkView`. Serializes the mutation clock so callbacks that captured an older time cannot erase a fresh proof or revive an already expired one. The lock-free cockpit read evaluates the time limits from its captured publication. Arm rechecks both limits under the existing coordinator lock and commits the request with no intermediate state. The bounded report counter records true-to-expired transitions observed by the coordinator while the same released paused epoch persists. |
| `PhoneLink.kt` | Supplies one coherent cockpit sample from the current session and rechecks current-session ownership for an Arm request. Records receipt on the same authenticated feedback path and supplies its original receipt timestamp to existing sender health logic. Adds the paused-proof-expiration count and latest monotonic time and age to the Connection report. The counter is session scoped and does not record a video or every render sample. |
| `ConnectionPolicy.kt` | Carries the current session's feedback eligibility with its link view and prevents Resume during a requested disconnect. The underlying `canArm` predicate is intact. |
| `MainActivity.kt` | Uses the coherent sample for the button and HUD. Keeps one Resume icon/tint across Waiting and Resume, updates Android enabled state, opacity, and accessibility text only when changed, and reflects the existing gyro calibration requirement in the button. The layout, 100 ms refresh, and tap-time guard remain. |
| `android/app/build.gradle.kts` | Bumps only the version name and version code. |

`ResumePublicationTest.kt` adds seven focused cases. The existing 100 ms neutral proof, 150 ms feedback freshness, 200 ms source hold, 60 Hz default, sender cadence logic, protocol and authentication remain in force. The hot sender path uses its existing lock and has no added UI lock, delay, or callback. Normal equivalent ACKs retain the same published state. A feedback publication carries one small immutable timing record so UI readers can sample without a lock. No new permission, dependency, Windows source, gestures, calibration, preferences, or pairing behavior is included. A rejected tap leaves the command unchanged. Actual expiry is shown without smoothing or delaying eligibility.

## Verification

- Headless production Kotlin check passed 233 tests. That run excludes three test classes that require Android/Gradle-generated resources or AndroidX preferences. The full Android JVM result is reported separately below.
- The new tests cover 5,000 normal updates, repeated same-epoch ACKs, delayed callback clock samples, a 198 ms gap, concurrent ACK/feedback/sender/UI reads, rejected/wrong-epoch/retired feedback, and the explicit Stop-to-Resume handshake. The existing suite covers background, focus loss, mode and center changes, reconnect, recovery, original input generation and Stop precedence.
- Gradle `testDebugUnitTest`, `lintDebug` and `assembleDebug` passed on the candidate. All **241 tests in 29 suites** passed (baseline 234). The focused state/policy/HUD run passed 67 checks. Lint reported **0 errors and 15 existing warnings**, with no new diagnostic. The APK verified under v2 signing, and its application ID, permissions, SDK levels and certificate matched the original Preview. Signing certificate SHA-256 `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`. APK SHA-256 `fc29bf2a52a051f3ab3685259913011cab69cfe4aaaa716184c5590b873a26f8`.

## Test on the phone

1. Keep the original signed 0.3.31 APK. Install 0.3.32 **over** it. In the cockpit, verify the new version and your saved steering mode, throttle direction, and haptics. Use Receiver 0.3.14 / Host 0.3.15 at 60 Hz on the same Wi-Fi. Pair again if needed.
2. Use the Windows game-controller view or a stationary test in Live for Speed. Manually Resume, apply light throttle, then press Stop. Check that PC output goes neutral, stays neutral, and the cockpit shows Paused. The Resume action stays in the same slot. During release acknowledgment and genuine neutral wait it must be dim and disabled. Only tap Resume after it is available.
3. Repeat ten Stop → wait → Resume cycles. In at least three cycles, leave it paused for 30–60 seconds and watch for the brief label/dim change. If Waiting recurs, try one tap during the wait. Output must stay neutral when fresh proof returns until you tap again. Repeat once after Home → reopen → Reconnect and once with Gyro mode and centering.
4. If a flicker recurs, note the local clock time and save the Android Connection report before reconnecting. Include `Paused neutral proof expirations`, the feedback gap statistics, and the PC timing log. Capture a short video of the cockpit if available. A proof-expiry count helps distinguish a genuine safety wait. This build has no on-device flicker result yet.

## Roll back without clearing settings

On Windows, use Android Platform Tools with USB debugging enabled. Both Preview APKs are debuggable and use the same ID and signing certificate. Downgrade from code 35 to code 34 with the original signed file and an in-place install.

```powershell
adb devices
adb install -r -d .\drivebench-android-preview-0.3.31.apk
adb shell dumpsys package com.drivebench.controller.preview | Select-String 'versionName|versionCode'
```

`-r` replaces the app while keeping its data. `-d` requests a version-code downgrade. Check for `Success` and version `0.3.31` before opening the app. If the device rejects the downgrade, leave the installed app in place. A same-signed 0.3.31 rebuild with a version code greater than 35 is the in-place fallback. Uninstalling or clearing storage would lose local preferences. The pairing credential is process memory only and may require a new pairing after either install. Both source snapshots and the original APK remain available. [Original 0.3.31 APK](https://chatgpt.com/library?file_id=libfile_f5d75de0a0148191892c8e65cdd13194&account_id=personal) · [Original matching source](https://chatgpt.com/library?file_id=libfile_ed65684790e48191ba7579e2c8d3ba46&account_id=personal) · [Android ADB install options](https://developer.android.com/tools/adb)
