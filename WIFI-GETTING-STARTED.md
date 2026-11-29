# Current matched update: Android0.3.7 + PC Receiver0.3.9

Update both together. Close the old receiver, extract the complete new ZIP into a new folder, run DriveBench.Receiver.exe, install the APK over DriveBench Preview, pair and tap Resume once. See RECOVERY_039.md and RECOVERY_039_BUILD_VERIFICATION.md for this update. The existing100ms source/output cutoff is retained. Native Windows Wi-Fi support is queried and its result recorded; firmware effect needs physical validation.

The earlier setup instructions below remain applicable; older version labels are historical.

> Current: **Android Preview0.3.4 + Windows Receiver0.3.5**. Read RECEIVER_035.md and WIFI_LOCK_REVIEW_2026-11-01.md. PC clock precision corrected; no new heartbeat. Priority3 Wi-Fi lock already exists in installed0.3.4. 67network/21core checks pass; physical pause resolution pending. Earlier setup notes are historical.

## Current phone update: Android Preview0.3.4

Keep Windows Receiver0.3.4. Install drivebench-android-preview-0.3.4.apk over existing DriveBench Preview, verify0.3.4, scan a fresh PC QR and Resume with fresh contacts. Read ANDROID_034.md for the corrected handshake, timing report and scoped Wi-Fi request. Earlier notes below are historical.

## Current PC update:0.3.4

Keep Android Preview0.3.3. Read RECEIVER_034.md. The PC now recovers a persistently unavailable released controller automatically, retains the first stop reason, preserves pairing, and requires fresh Resume afterward. Two attempts maximum until stable health resets the budget. Copy the whole ZIP into the existing receiver folder. Older notes below are historical.

## Current PC update: 0.3.3

Keep installed Android Preview 0.3.3. Read RECEIVER_033.md. If paired but phone Resume remains unavailable, use **Restart controller** on PC; the current output blocker appears on both screens. Complete PC ZIP replacement preserves executable path/firewall permission. Existing phone pairing survives controller restart, and fresh Resume is required. Earlier version notes below are historical.

# Current PC update: Receiver 0.3.2 + Android Preview 0.3.3

Use **drivebench-wifi-windows-x64-0.3.2.zip** with the installed phone app **DriveBench Preview 0.3.3**. Follow **RECEIVER_032.md**. This update separates incoming controls from outgoing feedback and fixes a reproduced feedback-stall failure case. No new phone APK or driver is required. Physical Windows pause resolution is still pending; older setup notes below are historical.

# Current PC update: Receiver 0.3.1 + Android Preview 0.3.3

Use **drivebench-wifi-windows-x64-0.3.1.zip** with the installed **DriveBench Preview 0.3.3**. Read **RECEIVER_031.md** for replacement in the existing PC receiver folder and fresh QR pairing. It removes the fixed forwarding wait, preserves source deadlines, and records processing-gap/rejection details if input expires. This update is built/tested but not yet physically observed on Windows. No new phone APK or driver is required. Older setup notes below are historical baseline instructions.

# Current candidate: DriveBench Preview 0.3.3

For the delivered **drivebench-android-preview-0.3.3.apk**, follow **ANDROID_PREVIEW_033.md**. It installs beside the observed working Android 0.3.2 and uses the same Windows Receiver 0.3.0. Enable the preview's own crDroid network access and scan a fresh QR. The preview retains the actual first pause cause and reduces repeated UI work; its physical behavior is not yet observed. The baseline instructions below remain for the original app.

# DriveBench — Android 0.3.2 with Windows Receiver 0.3.0

Use the matching **drivebench-android-0.3.2.apk** and **drivebench-wifi-windows-x64-0.3.0.zip**. The 0.3.1 selection change still encountered an unknown physical connection failure. Current 0.3.2 exposes the failing call/native exception. After one fresh QR attempt, use Connect → Connection details → Copy and return the report to choose the actual fix. The Windows receiver remains 0.3.0; no new PC download is required. Earlier 0.2.0 is offline-only, and 0.3.0 has the Wi-Fi detection bug.

## 1. Install on the phone

Open the new APK on your Realme. It uses the same development signing certificate as the delivered 0.2.0 build, so it can update that installation. No Android Studio is needed. If Android asks whether this browser/file manager may install the APK, allow that source to complete installation.

## 2. Start on the PC

Close the old DriveBench PC test application, then extract the **entire new receiver ZIP into its own folder**. Open **DriveBench.Receiver.exe**. The existing installed ViGEm driver is reused. This download installs no driver and requires no new PC development tools.

Keep both devices on the same Wi-Fi. Select your Wi-Fi adapter/address in the receiver and click **Start receiver**. If Windows asks, allow the receiver on **Private networks**. Start the receiver before opening LFS.

## 3. Pair once

On the phone choose **Connect → Scan the PC pairing QR**. Allow camera access for scanning and point at the QR in the PC window. The camera is used locally for this screen and closes when scanning ends; no Google Play services or online account is required.

Approve your phone in the PC pairing prompt. The QR expires in 60 seconds; **New pairing QR** creates a replacement if needed. Each new QR disconnects/revokes the previous phone. **Paste pairing text** is an alternative if you deliberately transfer the PC's copied pairing text to the phone. Treat that short-lived text like a pairing credential.

## 4. Resume and use the controls

Connection and approval messages stay visible. Resume is disabled until both channels and PC output are ready. Once connected, choose a control mode. For **Gyro steering**, hold your natural grip and tap **Center** first. Tap **RESUME**, keep the controls neutral while arming, then make fresh finger contact.

- **Touch steering:** drag the broad left pad sideways. In the right pad, slide **up** for throttle and **inward/left** for brake. Each finger's starting point is its neutral dot.
- **Gyro steering:** turn the phone like a steering wheel. Slide the left pad **up** for brake and the right pad **up** for throttle.
- **Brake priority:** braking cancels held throttle. Return the throttle thumb to its starting dot or lift/retouch before accelerating again.
- **STOP** on the phone clears driving input. The PC Stop button also releases input; its Esc shortcut applies while that PC window has focus.

Open LFS using the existing working controller mapping. Its DirectInput combined pedal axis remains a combined axis; this release does not turn it into independent simultaneous pedals. The app sends analog steering and pedals; gear changes, handbrake and other button actions are not included yet.

## Reconnect

The preview remembers pairing only while the applications remain open. If Wi-Fi is interrupted, bring the phone app back, choose **Reconnect to this PC**, then deliberately tap **Resume**. Previously held throttle is not restored. If either application was restarted or the PC pairing was reset, scan a new QR. Changing mode, opening phone settings, leaving the app, losing focus, or stale input releases driving; gyro calibration may need Center again.

## If the new connection cannot start

Check the selected PC address, that both devices share the same local Wi-Fi, and Windows Private-network permission for **DriveBench.Receiver.exe**. Guest Wi-Fi may isolate devices. The fixed listeners are **TCP 49174** and **UDP 49173**; an occupied port is reported rather than silently changed. This version uses private IPv4 addresses and has no cloud or Internet fallback.

These are setup notes for the new Wi-Fi feature. The working Windows/LFS controller baseline is accepted; no old diagnostic procedure is a prerequisite.

## Build scope

Both packages are development prototypes. Android compilation, deterministic input/wire checks, Windows cross-compilation and live Linux TCP/TLS/UDP checks were performed. This particular Android-to-Windows pairing/driver path has not yet been observed on your physical devices. No measured latency, battery-life, production-driver or crash-cleanup guarantee is claimed. Source and exact verification results accompany the project checkpoint.
