# Android0.3.12 game vibration — build verification

Android Preview0.3.12/versionCode15, package com.drivebench.controller.preview. Keep Windows Receiver/Host/Core0.3.10.

## Qualified results

- **135JVMtests/16suites/0failures/0errors/0skipped.** Existing131 plus4preference tests. Standalone JVM and Gradle run the same test set; counts are not doubled.
- **Gradle test/lint/assemble successful.** Initial restoration/build10m50s; final shared-cache --offline qualification11.9s with tools/android-cache/build.py. Cache logs preserved.
- **Lint0errors/15existingwarnings**, identical ID/severity/message multiset to0.3.11. Two style warnings introduced during development were resolved with string resources and the already-present core-ktx preference extension; no new dependency.
- Same Preview v2signer; package/version/API26/target35/existingVIBRATE permission, ZIP CRC, compiled preference key and setting string resources verified.
-635baselinefiles byte-identical outside allowed feature/version changes and prepended engineering records. Pedal mapper, controls, pointer dispatcher, haptic queue, steering/gyro, calibration, source publication, PC/network/protocol and thresholds unchanged. Edge-detector body retained; lifecycle observer only gains enabled gating.

## Focused checks

New tests cover defaultON; silent suppression without changing actual controls; pending-pulse cancellation on disable; silent reenable until an eligible new edge; and repeated identical preference updates retaining the current haptic gesture. Existing jitter, repeat-contact, fast-transition, stale work, cancellation, failed/blocked hardware and756Lab geometry checks still pass.

Android output source explicitly requests MEDIA/API33+ or GAME AudioAttributes/older. Its direct system touch gate is removed; no system-setting write or privileged bypass is added. Native Android preference storage/UI and crDroid motor-policy behavior were compiled/reviewed but not executed on a phone here. Interactive-OFF acceptance therefore remains a user device test.

## APK

- drivebench-android-preview-0.3.12.apk
- Bytes:4879946
- SHA256:c1013fc3b5ed895a78d507a2d3778cc5686ebe485ea86894a3f61655924c5fdc
- Preview signer SHA256:dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c

## Cache setup

The prior runtime cache was unavailable; valid existing locations were checked, then pinned SDK35/build-tools35.0.0/JDK17.0.17/Gradle8.11.1 and official Maven dependencies restored. The cache was moved outside per-project scratch to ~/.cache/drivebench-android. Its actual source build launcher was tested offline; setup.py then reported Reuse for JDK, Gradle, platform and build-tools, with no downloads/re-extraction. Python cache scripts passed py_compile. These reusable Linux helpers are included in source; SDK/cache binaries and the private signing key are excluded. Runtime-wide cache retention is best effort.

No dependency versions, network behavior or safety deadlines changed. Existing200ms hold/50ms position-age rules remain. This update changes vibration ownership and an app preference only; it does not claim a WiFi/Host fix or a forced override of master/media/firmware vibration policy.
