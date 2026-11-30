# Wi-Fi low-latency experiment

On Android 10 (API 29) and later, DriveBench requests `WIFI_MODE_FULL_LOW_LATENCY` when pairing or reconnect starts, before opening the connection to the PC. The same request stays held through pairing, connected idle time, driving, Stop, Resume, and transient recovery. Cancellation, timeout, terminal failure, or connection teardown ends it. Android controls when the mode takes effect based on foreground status, screen state, and Wi-Fi connectivity.

Home, app switching, screen-off, and Activity recreation leave pairing or the existing Receiver connection running in a connected-device foreground service. Use the notification to return to DriveBench or disconnect. On Android 13 and later, allow notifications to see that action in the notification drawer. Denial still permits the foreground service and the app's Disconnect action.

Swiping DriveBench away from Recents ends pairing or the Receiver connection, clears controls, releases the Wi-Fi lock, and removes the service notification. If the link has already gone down, the Receiver and Host watchdogs still return the pad to neutral. Reopening starts disconnected and keeps saved PCs and settings.

Losing interactive access immediately drops local touch ownership and stops publishing active input. A driving session sends the existing authenticated Stop command and remembers the intent to drive. When the cockpit returns, a clean Stop acknowledgement, current neutral proof, fresh foreground input, and normal Receiver readiness and feedback checks permit one automatic Resume. A stopped or idle session stays stopped or idle. An active recovery keeps its original deadline, and explicit Stop, invalid acknowledgements, or a Receiver fault cancel automatic restoration. Existing control-channel ticks and feedback reception continue in the service. Android can still end the process, withdraw network access, or restrict Wi-Fi low-latency operation.

## Cockpit Pause icon

Tap the two-bar icon to send one Xbox 360 Start (Menu) press. While connected and safely idle, you can tap it in the game's controller settings to bind the game's Pause action. The icon also works while driving. The game controls what the button does. Use the connection menu for **Stop controls** or **Resume**. Pair with Receiver 0.3.28 and Host 0.3.21 or later for the Start button. With an older compatible Receiver, the app keeps the existing driving controls and disables the icon.

Use the same source and signing configuration to build both arms:

```sh
sh ./gradlew -PdrivebenchWifiLowLatency=true assembleDebug
sh ./gradlew -PdrivebenchWifiLowLatency=false assembleDebug
```

These commands are for local development from `android/`. The flag defaults to `true`. For device comparisons, use the two APK assets from the same GitHub Release so code and signing match.

1. Check **Connect → Connection details** or run `adb logcat -s DriveBenchWifi:I`. Expect one `acquired (pairing began)` entry before connecting, with `held=true` through idle, Resume, and Stop. Check for release on disconnect, cancelled or failed pairing, and timeout. Reconnect to verify a new request. Verify that Home, screen-off, and recreation keep the request held while the connection survives. Check that active input falls neutral during suspension, foreground restoration waits for fresh input, and a session stopped before leaving stays stopped. For the disabled arm, confirm the skipped request.
2. Alternate enabled and disabled runs of equal duration at the same input rate, with the same controller phone, hotspot phone, Windows Receiver, device positions, and workload. Use the existing Windows capture and Receiver timing logs plus Android connection details or the existing latency/HUD exports. Compare the count and duration of input gaps and bursts, `PacketAge` rejections, and feedback-age excursions over 150 ms. Record test duration and the lock state for each run.
3. Interpret `held=true` as framework lock state. Compare the measurements across runs to evaluate any change in stalls. Firmware behavior and the root cause require separate evidence.

## GitHub Actions delivery

Download signed APKs from the release's **Assets** section. The `preview` APK enables Wi-Fi low latency and `preview-wifi-off` is the comparison build. Both install as `com.drivebench.controller.preview` with the same version code and signing identity.

1. Complete changes and checks and push the intended commit through the normal branch workflow. Increase `versionCode` and set `versionName` before delivering a new version.
2. When a downloadable build is requested, push a new `android-v<versionName>` tag pointing to the intended commit on `main`. The tag starts **Build and release Android APKs**. To run it manually, select that tag in **Run workflow** and enable **publish**. Branch and pull-request runs verify the project without signing or publishing.
3. Confirm the run succeeded and the release contains both standalone APKs, the Windows Receiver and Host ZIP, `SHA256SUMS.txt`, and `SOURCE_COMMIT.txt`. Check the asset hashes and that the source commit matches the intended tag. Share the verified release page and direct asset links. Extract the Windows ZIP into a new folder and open `DriveBench.Receiver.exe` from there so it launches the bundled Host.

Configure these repository Actions secrets using the existing Preview keystore and its credentials:

- `DRIVEBENCH_PREVIEW_KEYSTORE_B64`
- `DRIVEBENCH_PREVIEW_STORE_PASSWORD`
- `DRIVEBENCH_PREVIEW_KEY_ALIAS`
- `DRIVEBENCH_PREVIEW_KEY_PASSWORD`

The release workflow checks the APK against the shipped Preview certificate SHA-256 `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`. Keep the private key in an approved secret store. A certificate alone cannot sign updates. Local debug builds without the Preview keystore are for development and cannot update an installation signed by that identity.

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
