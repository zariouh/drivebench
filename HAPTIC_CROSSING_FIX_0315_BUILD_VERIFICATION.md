# Android0.3.15 neutral-crossing correction — verification

- Actual Kotlin2.1.20/JVM17/JUnit4.13.2:20focused cases,6failures with old detector; same20pass with corrected detector. Real mapper/engine used, including Float rounding and simultaneous steering lifecycle.
- Full Android JVM suite:168tests/20suites,0failures/errors/skips.160baseline+8regressions; only existing coast expectation corrected to preserve pending boundary feedback while keeping coast silent.
- Gradle test/lint/assemble success; final --offline build 65.7s using restored cache.
- Lint0errors/15warnings; exact baseline ID/severity/message multiset. No dependencies or permissions added.
- Preview v2signer matches, package/version/API26-target35/VIBRATE/classes/preference keys/ZIP CRC verified.
- 746baseline files byte-identical outside listed detector/test/version changes and prepended records. Actual mapper/input publication/dispatch, native vibration backend/settings/UI, PC/network/safety untouched; source hash evidence included.

APK:drivebench-android-preview-0.3.15.apk
Bytes:4632203
SHA256:8c4f4d70ed0cf1ababf6fd207a7c22c585c03fffeff4c6f503f635bda5f9317c
SignerSHA256:dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c

JVM reproduction proves the state-loss defect, not the exact unlogged user gesture or physical motor playback. No native phone/Windows/ViGEm/LFS execution. The separate PC host-progress failure remains unresolved and unchanged. Existing worker40ms stale-drop guard is intentionally preserved; long-idle fresh-request test verifies age starts at crossing.

Raw red/green logs, final test XML/lint/build/signature/badging/cache/scope evidence, Android source patch and supplied-run evidence are in verification/haptic-crossing-fix-0.3.15/.
