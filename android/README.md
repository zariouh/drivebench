# DriveBench Android Preview

Install the signed Android APK and extract the matching Windows Receiver and Host ZIP. Connect to the Receiver by scanning a fresh pairing QR or selecting a saved PC. Keep the controls neutral while the phone and Receiver synchronize and confirm readiness. Controls activate automatically. In Gyro mode, tap Center in your natural grip if calibration is needed.

Home, app switching, screen-off, and Activity recreation keep the connection in the foreground service. The app releases interactive controls on loss of focus and restores them automatically when the cockpit returns with fresh input and current Receiver proof. Switching steering mode or recentering also starts a fresh safety check. Recoverable input interruptions use the existing bounded neutral recovery. A terminal fault ends the connection and shows why to reconnect.

Swiping DriveBench out of Recents ends pairing or the Receiver connection, releases controls and the Wi-Fi request, and removes the service notification. Reopening starts disconnected with saved PCs and settings intact. On Android 13 and later, allow notifications to see the service's Disconnect action in the notification drawer.

## Cockpit Pause icon

The two-bar icon sends one Xbox 360 **X** button press and release. It works during driving and while safely connected with neutral output. Choose the game's controller binding and tap the icon when prompted. DriveBench uses the ordinary face-button mask `0x4000`, which was unused in its output. The previous Start/Menu mapping opened the on-screen keyboard in Live for Speed on the reported setup. Verify Xbox X in LFS's Wheel/Joystick or Buttons settings. Direct assignment depends on whether LFS exposes Pause as a controller binding. [Live for Speed controls documentation](https://en.lfsmanual.net/wiki/Options/Controls) · [Microsoft XInput button masks](https://learn.microsoft.com/en-us/windows/win32/api/xinput/ns-xinput-xinput_gamepad)

Android Preview 0.3.51 requires Receiver 0.3.29 for automatic controls. Use the bundled Host 0.3.22 for the X mapping.

## Wi-Fi low latency

On Android 10 and later, DriveBench requests `WIFI_MODE_FULL_LOW_LATENCY` before pairing or reconnect. The request lasts until cancellation, failure, or session teardown, including while an active connection is backgrounded. Android controls when low latency takes effect. In **Connect → Connection details** or `adb logcat -s DriveBenchWifi:I`, `held=true` describes the framework lock. Wireless behavior requires separate measurement.

The optional `-PdrivebenchWifiLowLatency=false` Gradle flag remains available for local development comparisons. Normal CI and release delivery explicitly build the latency-enabled configuration.

## GitHub Actions delivery

1. Complete the implementation and workflow checks. Increase `versionCode`, set `versionName`, and push the intended commit through the normal branch workflow.
2. Push a new `android-v<versionName>` tag pointing to the intended commit on `main`. For a manual run, select that tag in **Build and release Android APK** and enable **publish**.
3. Verify that the release's **Assets** section contains one signed Preview APK with Wi-Fi low latency enabled, the matching Windows x64 ZIP, `SHA256SUMS.txt`, and `SOURCE_COMMIT.txt`. Verify the source commit and hashes before sharing links.

The APK keeps application ID `com.drivebench.controller.preview` and the existing Preview certificate. The release job uses these repository Actions secrets.

- `DRIVEBENCH_PREVIEW_KEYSTORE_B64`
- `DRIVEBENCH_PREVIEW_STORE_PASSWORD`
- `DRIVEBENCH_PREVIEW_KEY_ALIAS`
- `DRIVEBENCH_PREVIEW_KEY_PASSWORD`

The pinned Preview certificate SHA-256 is `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`. Keep the private key in approved secret storage. Debug APKs signed with the local debug key cannot update an installation signed with the Preview certificate.

## Historical build notes

Current matched candidate: Android Preview0.3.6/code9 + PC Receiver0.3.8, recovery capability2 and one-second NEUTRAL recovery eligibility. Original100ms source/Host cutoff unchanged. See ../RECOVERY_038.md.

Current candidate: **Preview0.3.5/code8**, matched with PC Receiver0.3.7. See `../WIRELESS_RECOVERY_037.md`. The existing Preview signer/application ID is retained; native-device acceptance remains pending. Historical build notes below remain reference.

# DriveBench Android 0.3.2 — detailed-error build

Physical 0.3.1 pairing still failed with a generic interruption. This build exposes the actual call/native exception and adds **Connect → Connection details → Copy**. It does not claim to fix the underlying connection cause. Keep PC Receiver 0.3.0, scan a fresh QR and return the error report. The installed version appears in the heading; reports are local, bounded and scrubbed. No new permission or transport/driver change is included.

Native landscape driving controls with QR-paired local Wi-Fi input. Patch 0.3.1 fixes selection when Wi-Fi is available but not the default data network, preserves pairing errors and disables disconnected Resume. Use with the matching **DriveBench Wi-Fi receiver 0.3.0**. This replaces the offline-only 0.2.0 preview; the PC/LFS baseline is accepted as working.

Read `WIFI-GETTING-STARTED.md` in the project root for installation, scan/approve/Resume and the two control modes. This APK uses the same development key as the delivered 0.2.0 APK. It requests Internet/network-state access for the local connection and camera permission only for the optional pairing scanner. AndroidX also defines an internal signature permission for non-exported receiver handling. No account, location, storage permission or Google Play services is required.

MainActivity and the custom control surface are native Kotlin. An isolated CameraX/ZXing screen scans the PC QR. The platform TLS socket verifies the exact scanned certificate fingerprint; full-state UDP is HMAC-authenticated. Pairing/reconnect credentials are memory-only in this preview. Background/focus loss clears input, and backgrounding closes the network session. Reconnect and Resume are deliberate.

Toolchain: JDK 17, Gradle 8.11.1, AGP 8.9.2, Kotlin 2.1.20, compile/target SDK 35, Build Tools 35.0.0, minimum API 26. The wrapper distribution checksum is pinned. CameraX 1.4.2 / Activity 1.10.1 are pinned to this SDK-compatible build; ZXing core is 3.5.4. Exact runtime dependency evidence is retained in verification.

From this directory: `./gradlew --no-daemon testDebugUnitTest lintDebug assembleDebug` (Windows: `gradlew.bat`). Install the SDK packages through sdkmanager and set ANDROID_HOME. Never distribute local.properties, caches, build outputs or signing keys in the source checkpoint. The APK is `app/build/outputs/apk/debug/app-debug.apk`.

Current report-build results are in `ANDROID_032_BUILD_VERIFICATION.md`; prior selection results are in `ANDROID_031_BUILD_VERIFICATION.md`; historical networking/Windows results are in `NETWORK_BUILD_VERIFICATION.md`; the prior `ANDROID_BUILD_VERIFICATION.md` records the historical 0.2.0 offline build. Physical phone execution/rendering/sensors and the new real Android-to-Windows session remain unobserved. No remote GitHub build is claimed. App source is MIT; APK third-party licenses/notices are under assets; Gradle wrapper notices accompany its scripts/JAR. Full SDK/JDK/Gradle distributions are not included.
