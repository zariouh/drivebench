# Android0.3.13 vibration repair — build verification

AndroidPreview0.3.13/code16, existingPC0.3.10. User0.3.12physical test failed;0.3.11withInteractiveON is the positive reference. Exact device rejection reason remains unknown.

- **144JVMtests/17suites/0failures/0errors/0skipped**:135existing+9new route/dispatcher checks.
- **Gradle test/lint/assemble BUILD SUCCESSFUL**; retained cache, --offline, 55.9seconds.
- **Lint0errors/15warnings**, exact baseline ID/severity/message set. No new dependency or permission.
- Preview v2signer matches; package/code/name/API26/target35/VIBRATE, ZIP CRC, compiled Test/status resources, policy classes and preference key verified.
- 673baselinefiles byte-identical outside listed haptic/UI/version changes and prepended records. Actual onTouchEvent and inputPulse text identical. Mapper/engine/dispatcher/queue/detector/steering/gyro/PC/network/safety unchanged.

New tests restoreTOUCHwhenInteractiveON regardlessmedia0, choosePhysicalDetent33+whenOFF, handlezero/unsetintensityandoldSDKfallback, issueoneAPIcallwithoutdoublepulse, exposeerrorsandretrythenextcall, rejectcancelledtokens and switchroutewithoutrestart. Existing blocked-worker/stale/cancel/repeat/jitter/bounds/pedal-reference tests remain passing.

Status/Test logic is local and never publishes controls or changes system settings. System settings are cached at worker setup/focus/test; actual pedal pulses do not query settings. Manualtests have a generation token, onependinglimit and dialog/background/disable cancellation. An APIreturn is not playback acknowledgement; no automaticsecondrouteattempt can accidentallydoublepulse.

**APK:**drivebench-android-preview-0.3.13.apk
Bytes:4882358
SHA256:9890f2fc909c7ab7a1194ff8e592a5978ed0539de9b272a5cce239d69a908a3a
SignerSHA256:dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c

Reproduce with retained DRIVEBENCH_ANDROID_CACHE and external DRIVEBENCH_PREVIEW_KEYSTORE: python3 tools/android-cache/build.py --offline :app:testDebugUnitTest :app:lintDebug :app:assembleDebug . Source exports exclude SDK/caches/private key. All raw XML/lint/build/signature/scope evidence is in verification/haptic-repair-0.3.13/.

No nativeAndroid/phone/ViGEm/LFS execution occurred here. Public Android source distinguishesTouch,Media andPhysicalEmulation policy, but does not prove this ROM's actual setting values or reject reason. User should testSettingsbuttonONandOFF and copy status if silent. No guaranteed hardware fix or network/Host repair is claimed.
