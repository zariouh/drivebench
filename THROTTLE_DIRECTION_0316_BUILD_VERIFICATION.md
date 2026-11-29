# Android0.3.16 Throttle Direction — verification

- **191 JVM tests /22 suites /0 failures /0 errors /0 skipped**:168baseline+23focused direction/persistence cases. All original test expectations unchanged.
- **54 focused actual Kotlin2.1.20/JVM17/JUnit cases pass**, including original and mirrored independent Lab vectors (756each), smooth/exclusive controls, repeated contact transitions, live switch/fresh touch/old-ID lifecycle, steering, neutral haptics/long hold, gyro and graphics snapshots.
- **Full Gradle test/lint/assemble success** in 532.5s including dependency restoration. **Offline assembleDebug success** in 10.1s,37tasks up-to-date; no final assembly downloads.
- **Lint0errors /15existing warnings**, exact ID/severity/message multiset equal to0.3.15. No dependency or permission additions.
- **Preview v2signer matches**; package com.drivebench.controller.preview, code19/name0.3.16, minAPI26/target35/VIBRATE, compiled selector/arrow/accessibility resources, direction/persistence classes and keys, ZIP CRC verified.
- **786 baseline files byte-identical** outside7existing Android edits and2prepended continuity records. onTouchEvent/inputPulse/input-time guards/gyro code/haptic settings UI and brake/curve calculation body protected byte-for-byte. Haptic backend/queue/detector/preferences, routing, protocol/PC/network/safety unchanged.

Production preferences adapter tests use a SharedPreferences contract fake and fresh connections to verify immediate apply, UP/DOWN reload, default/invalid values and preservation of calibration/haptics/pairing. Actual Android disk/process restart not executed. No native phone/Windows/ViGEm/LFS or physical vibration playback performed; confirm comfort, start-point/fulltravel, native lifecycle and selected settings after restart on phone.

APK:drivebench-android-preview-0.3.16.apk
Bytes:4637159
SHA256:16b29590fb98f7d2311afa2b9acb698654d82e16d0ad93aad007d92976102386
SignerSHA256:dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c

Changed app files: ThrottleDirection.kt, AdaptivePedalMapper.kt, ControlEngine.kt, ThrottleDirectionPreferences.kt, MainActivity.kt, ControllerView.kt, InputPublication.kt, res/values/strings.xml, app/build.gradle.kts, ThrottleDirectionTest.kt, ThrottleDirectionPreferencesTest.kt. Full rationale and phone acceptance steps: THROTTLE_DIRECTION_0316.md. Raw test/lint/build/signature/cache/source patch/scope evidence: verification/throttle-direction-0.3.16/.
