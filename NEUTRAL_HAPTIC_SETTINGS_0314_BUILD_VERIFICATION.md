# Android0.3.14 neutral haptic settings — verification

AndroidPreview0.3.14/code17; PC0.3.10 unchanged. User physically accepted0.3.13 routing with Interactive haptics ON and OFF; routing remains byte-identical.

- **160 JVM tests /19 suites /0 failures /0 errors /0 skipped.**144 existing +16 focused settings/preferences/preview cases.
- **Gradle test/lint/assemble BUILD SUCCESSFUL, --offline, 85.4s.** Final source compiled after the preference-helper correction; all tests passed again. Caches populated after a runtime reset and retained in workspace; no final-build downloads.
- **Lint0 errors /15 existing warnings**, exact ID/severity/message multiset equal to0.3.13. No dependency or permission additions.
- **Same Preview v2 signer**, package com.drivebench.controller.preview, code17/name0.3.14, minAPI26/target35/VIBRATE, compiled settings resources/classes/keys, ZIP CRC verified.
- **705 baseline files byte-identical** outside5existing Android changes and2prepended continuity records. Historical records retained. Actual onTouchEvent/inputPulse/native send/system-read bodies match baseline. Adaptive mapping, engine, dispatcher, queue, edge detector, steering/gyro/network/PC/safety unchanged.

Production preference adapter tests verify save/load through SharedPreferences interfaces, asynchronous apply rather than commit, all30on-off/intensity/duration combinations on fresh connections, preservation of old disabled/unrelated settings. Codec/spec/preview tests cover invalid values, bounded duration, native amplitude ranges, honest fallback, no hardware, cancelled/superseded/rejected preview scheduling and latest-choice playback. The standard Android disk implementation and an actual Android process restart were not executed in these JVM tests.

No phone/emulator/Windows/ViGEm/LFS execution here. Physical feel/adjacent timing precision, ROM scaling and actual amplitude behavior remain phone acceptance checks. The UI only presents amplitude presets when Android reports support; otherwise all presets resolve to the one native default amplitude and choices are hidden. Supported one-shot duration requests do not guarantee exact motor timing.

APK: drivebench-android-preview-0.3.14.apk
Bytes: 4774202
SHA256: 045d429f0b04a0eda45838580bb98d51e36e4ad7133b29c96cdf7fd67f5ad389
SignerSHA256: dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c

Raw test XML, lint XML/text/HTML, build logs, cache record, signature/badging, APK metadata, scope hashes and source patch are in verification/neutral-haptic-settings-0.3.14/.
