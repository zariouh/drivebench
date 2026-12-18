# DriveBench Android Preview

Install the signed Android APK and extract the matching Windows Receiver and Host ZIP. Connect to the Receiver by scanning a fresh pairing QR or selecting a saved PC. Keep the controls neutral while the phone and Receiver synchronize and confirm readiness. Controls activate automatically. In Gyro mode, tap Center in your natural grip if calibration is needed.

Home, app switching, screen-off, and Activity recreation keep the connection in the foreground service. The app releases interactive controls on loss of focus and restores them automatically when the cockpit returns with fresh input and current Receiver proof. Switching steering mode or recentering also starts a fresh safety check. Recoverable input interruptions use the existing bounded neutral recovery. A terminal fault ends the connection and shows why to reconnect.

Swiping DriveBench out of Recents ends pairing or the Receiver connection, releases controls and the Wi-Fi request, and removes the service notification. Reopening starts disconnected with saved PCs and settings intact. On Android 13 and later, allow notifications to see the service's Disconnect action in the notification drawer.

## USB tethering

Use **Connect → Connection type → USB** with the matching Receiver in USB mode. Choose the **IPv6 link-local** entry on Windows when available. Enable USB tethering on the controller phone and scan the Receiver’s USB pairing QR the first time or when its address changes. Android 0.3.60 and later reuse the saved trust when the QR has the same verified Receiver identity, including when switching from Wi-Fi to IPv6 USB. The phone remembers a separate address for each connection type and resolves the IPv6 interface scope on each USB attempt. See the [USB setup and compatibility guide](../WIFI-GETTING-STARTED.md#connect-by-usb).

USB uses scoped IPv6 or verified IPv4 interface binding for both Android sockets and an explicit transport check in TLS. The connection details and diagnostic ZIP report the selected adapter and socket binding. Physical device support depends on the phone’s tethering and kernel and the PC’s USB network driver.

## Cockpit Pause icon

The two-bar icon sends one dedicated Xbox 360 **Start/Menu** press and release using XInput mask `0x0010`. The game owns its bindings. Start/Menu requires Receiver 0.3.30 and Host 0.3.23 or later with the negotiated Start/Menu capability. Use the Windows bundle from the same release for current fixes. An older peer that supports automatic controls can still drive with the cockpit button unavailable.

The earlier 0.3.50 implementation mapped Start to `0x0010` in source. The on-screen keyboard reported in Live for Speed still needs an in-game reproduction and raw controller readback on the gaming PC. See the [verification procedure](../tools/latency/README.md#startmenu-and-the-lfs-keyboard).

## UDP transmission

Select 60, 90, 120, 144, 165, 200, 240 or 500 Hz in Control Center under Advanced & Diagnostics. New installations and unknown values use 120 Hz. Existing selections persist. A pending wait finishes normally and the next wait uses the current selection. All rates are targets. A late wake never triggers catch-up sends. Faster targets can repeat a snapshot with its original timestamp. Touch, gyro delivery and display refresh remain hardware-dependent.

Use the matching Windows package for 165, 200, 240 and 500 Hz. The experimental 240 and 500 Hz targets are intended for fast touch delivery. Gyro requests remain capped at 200 Hz. Higher rates increase network, sensor and CPU work and may reduce battery life or cause thermal throttling. Return to 120 Hz if fresh output consistency suffers. See [protocol details](../WIFI_PROTOCOL.md#optional-transmission-rates).

## Gyro calibration

Center stores the current grip. Home and returning in the same landscape orientation preserve that reference and reset transient filter state. Reconnect, a mode change, or a reversal of Android's landscape display requires a fresh Center in Gyro mode. A new driving grant requires a fresh measured pose inside the calibrated 1.2° neutral region. The app sends neutral output while preparing. The time-based gyro filter uses a 20 ms time constant. Eligible transient recovery can keep an intentional turn. See the [gyro audit and capture procedure](../tools/latency/README.md#gyro-and-long-session-audit).

## Wi-Fi low latency

On Android 10 and later, DriveBench requests `WIFI_MODE_FULL_LOW_LATENCY` before pairing or reconnect. The request lasts until cancellation, failure, or session teardown, including while an active connection is backgrounded. Android controls when low latency takes effect. In **Connect → Connection details** or `adb logcat -s DriveBenchWifi:I`, `held=true` describes the framework lock. Wireless behavior requires separate measurement.

The optional `-PdrivebenchWifiLowLatency=false` Gradle flag remains available for local development comparisons. Normal CI and release delivery explicitly build the latency-enabled configuration.

## Exporting an unsuccessful connection attempt

Open **Connect → Connection details → Export Diagnostics** after the attempt. The ZIP's `connection.txt` keeps the most recent unsuccessful pairing or reconnect in this Android process, including its elapsed-realtime timestamp, stage, outcome, exception types and a recognized socket error code when available. `ENDPOINT_VALIDATION` identifies an invalid connection address and `RECONNECT_AUTH` identifies a failure in the saved-trust exchange. A later successful connection preserves that record. The entry also includes recent framework Wi-Fi lock transitions. No invitation text, address, credential or raw exception message is included in this entry. Export before closing the process.

## Recording a control interruption

The signed previewRelease APK has an opt-in latency capture in **Control Center → Advanced & Diagnostics**. Pair it with a recording from the matching Windows bundle to correlate input timing, feedback, and the on-screen feedback warning. Follow the [full-session capture procedure](../tools/latency/README.md).

## GitHub Actions delivery

The test candidate uses the non-debuggable `previewRelease` variant with the production properties in `verification/preview-options.sh`. D8 packages the application without R8 minification or resource shrinking. The signing workflow checks the actual DEX identity and diagnostics. Packaged profile assets do not establish device ART compilation state. Run `bash verification/check-preview-input.sh` from the repository root for the focused release regressions. Candidate branches do not need a release tag.

For a separately authorized release with a numeric version name only

1. Complete the implementation and workflow checks. Increase `versionCode`, set `versionName`, and push the intended commit through the normal branch workflow.
2. Push a new `android-v<versionName>` tag pointing to the intended commit on `main`. For a manual run, select that tag in **Build and release Android APK** and enable **publish**.
3. Verify that the release's **Assets** section contains one signed Preview APK with Wi-Fi low latency enabled, the matching Windows x64 ZIP, `SHA256SUMS.txt`, and `SOURCE_COMMIT.txt`. Verify the source commit and hashes before sharing links.

The APK keeps application ID `com.drivebench.controller.preview` and the existing Preview certificate. The release job uses these repository Actions secrets.

- `DRIVEBENCH_PREVIEW_KEYSTORE_B64`
- `DRIVEBENCH_PREVIEW_STORE_PASSWORD`
- `DRIVEBENCH_PREVIEW_KEY_ALIAS`
- `DRIVEBENCH_PREVIEW_KEY_PASSWORD`

The pinned Preview certificate SHA-256 is `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`. Keep the private key in approved secret storage. Debug APKs signed with the local debug key cannot update an installation signed with the Preview certificate.

## Android runtime lifecycle smoke

On a dedicated Android test device with an unlocked screen and a ready, reachable Receiver, build the local debug app and instrumentation package with `./gradlew -PdrivebenchWifiLowLatency=true assembleDebug assembleDebugAndroidTest`. Install both APKs from that local build. Generate a fresh pairing QR on the test Receiver and pass the pairing URI as the `pairing` argument to the runner. Keep the URI private and use a test installation.

```bash
adb shell am instrument -w -e pairing "'$pairing_uri'" \
  com.drivebench.controller.preview.test/com.drivebench.controller.ConnectionLifecycleSmoke
```

The runner exercises the actual Activity, service and network connection through first pairing, Home and return, screen off and on, recreation, task removal, disconnected reopen and saved reconnect. For a cross-transport test, first connect successfully using the other transport and disconnect. Restart Receiver in the new mode and pass its fresh pairing URI with `-e reuse_saved_trust true`. For the Wi-Fi to USB regression, use an IPv6 USB QR. The runner checks that both saved addresses and the original credentials remain available in encrypted storage after switching. The instrumented package is a development test tool. The release workflow still distributes one signed latency-enabled app APK.

## Historical build notes

Historical matched candidate: Android Preview0.3.6/code9 + PC Receiver0.3.8, recovery capability2 and one-second NEUTRAL recovery eligibility. Original100ms source/Host cutoff unchanged. See ../RECOVERY_038.md.

Historical candidate: **Preview0.3.5/code8**, matched with PC Receiver0.3.7. See `../WIRELESS_RECOVERY_037.md`. The existing Preview signer/application ID is retained; native-device acceptance remains pending. Historical build notes below remain reference.

# DriveBench Android 0.3.2 — detailed-error build

Physical 0.3.1 pairing still failed with a generic interruption. This build exposes the actual call/native exception and adds **Connect → Connection details → Copy**. It does not claim to fix the underlying connection cause. Keep PC Receiver 0.3.0, scan a fresh QR and return the error report. The installed version appears in the heading; reports are local, bounded and scrubbed. No new permission or transport/driver change is included.

Native landscape driving controls with QR-paired local Wi-Fi input. Patch 0.3.1 fixes selection when Wi-Fi is available but not the default data network, preserves pairing errors and disables disconnected Resume. Use with the matching **DriveBench Wi-Fi receiver 0.3.0**. This replaces the offline-only 0.2.0 preview; the PC/LFS baseline is accepted as working.

Read `WIFI-GETTING-STARTED.md` in the project root for installation, scan/approve/Resume and the two control modes. This APK uses the same development key as the delivered 0.2.0 APK. It requests Internet/network-state access for the local connection and camera permission only for the optional pairing scanner. AndroidX also defines an internal signature permission for non-exported receiver handling. No account, location, storage permission or Google Play services is required.

MainActivity and the custom control surface are native Kotlin. An isolated CameraX/ZXing screen scans the PC QR. The platform TLS socket verifies the exact scanned certificate fingerprint; full-state UDP is HMAC-authenticated. Pairing/reconnect credentials are memory-only in this preview. Background/focus loss clears input, and backgrounding closes the network session. Reconnect and Resume are deliberate.

Toolchain: JDK 17, Gradle 8.11.1, AGP 8.9.2, Kotlin 2.1.20, compile/target SDK 35, Build Tools 35.0.0, minimum API 26. The wrapper distribution checksum is pinned. CameraX 1.4.2 / Activity 1.10.1 are pinned to this SDK-compatible build; ZXing core is 3.5.4. Exact runtime dependency evidence is retained in verification.

From this directory: `./gradlew --no-daemon testDebugUnitTest lintDebug assembleDebug` (Windows: `gradlew.bat`). Install the SDK packages through sdkmanager and set ANDROID_HOME. Never distribute local.properties, caches, build outputs or signing keys in the source checkpoint. The APK is `app/build/outputs/apk/debug/app-debug.apk`.

Current report-build results are in `ANDROID_032_BUILD_VERIFICATION.md`; prior selection results are in `ANDROID_031_BUILD_VERIFICATION.md`; historical networking/Windows results are in `NETWORK_BUILD_VERIFICATION.md`; the prior `ANDROID_BUILD_VERIFICATION.md` records the historical 0.2.0 offline build. Physical phone execution/rendering/sensors and the new real Android-to-Windows session remain unobserved. No remote GitHub build is claimed. App source is MIT; APK third-party licenses/notices are under assets; Gradle wrapper notices accompany its scripts/JAR. Full SDK/JDK/Gradle distributions are not included.
