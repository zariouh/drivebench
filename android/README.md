# DriveBench Android 0.4.0

Install the signed Android APK and extract the matching Windows Receiver and Host ZIP. Connect to the Receiver by scanning a fresh pairing QR or selecting a saved PC. Keep the controls neutral while the phone and Receiver synchronize and confirm readiness. Controls activate automatically. In Gyro mode, tap Center in your natural grip if calibration is needed.

Home, app switching, screen-off, and Activity recreation keep the connection in the foreground service. The app releases interactive controls on loss of focus and restores them automatically when the cockpit returns with fresh input and current Receiver proof. Switching steering mode or recentering also starts a fresh safety check. Recoverable input interruptions use the existing bounded neutral recovery. A terminal fault ends the connection and shows why to reconnect.

Swiping DriveBench out of Recents ends pairing or the Receiver connection, releases controls and the Wi-Fi request, and removes the service notification. Reopening starts disconnected with saved PCs and settings intact. On Android 13 and later, allow notifications to see the service's Disconnect action in the notification drawer.

## USB tethering

Use **Connect → Connection type → USB** with the matching Receiver in USB mode. Choose the **IPv6 link-local** entry on Windows when available. Enable USB tethering on the controller phone and scan the Receiver’s USB pairing QR the first time or when its address changes. Android 0.3.60 and later reuse the saved trust when the QR has the same verified Receiver identity, including when switching from Wi-Fi to IPv6 USB. The phone remembers a separate address for each connection type and resolves the IPv6 interface scope on each USB attempt. See the [USB setup and compatibility guide](../WIFI-GETTING-STARTED.md#connect-by-usb).

USB uses scoped IPv6 or verified IPv4 interface binding for both Android sockets and an explicit transport check in TLS. The connection details report the selected adapter and socket binding. Physical device support depends on the phone’s tethering and kernel and the PC’s USB network driver.

## Cockpit Pause icon

The two-bar icon sends one dedicated Xbox 360 **Start/Menu** press and release using XInput mask `0x0010`. The game owns its bindings. Start/Menu requires Receiver 0.3.30 and Host 0.3.23 or later with the negotiated Start/Menu capability. Use the Windows bundle from the same release for current fixes. An older peer that supports automatic controls can still drive with the cockpit button unavailable.


## UDP transmission

Select 60, 120, 240 or 500 Hz in Control Center under Advanced & Diagnostics. New installations and unknown values use 120 Hz. Supported selections persist. Retired 90, 144, 165 and 200 Hz preferences resolve to 120 Hz. A pending wait finishes normally and the next wait uses the current selection. All rates are targets. A late wake never triggers catch-up sends. Faster targets can repeat a snapshot with its original timestamp. Touch, gyro delivery and display refresh remain hardware-dependent.

Use the matching Windows package for 240 and 500 Hz. Gyro requests stay at or below 200 Hz. Higher transmission rates increase network and CPU work and may reduce battery life or cause thermal throttling. Return to 120 Hz if fresh output consistency suffers. See [protocol details](../WIFI_PROTOCOL.md#optional-transmission-rates).

## Gyro calibration

Center stores the current grip. Home and returning in the same landscape orientation preserve that reference and reset transient filter state. Reconnect, a mode change, or a reversal of Android's landscape display requires a fresh Center in Gyro mode. A new driving grant requires a fresh measured pose inside the calibrated 1.2° neutral region. The app sends neutral output while preparing. The time-based gyro filter uses a 20 ms time constant. Eligible transient recovery can keep an intentional turn.

## Wi-Fi low latency

On Android 10 and later, DriveBench requests `WIFI_MODE_FULL_LOW_LATENCY` before pairing or reconnect. The request lasts until cancellation, failure, or session teardown, including while an active connection is backgrounded. Android controls when low latency takes effect. In **Connect → Connection details** or `adb logcat -s DriveBenchWifi:I`, `held=true` describes the framework lock. Wireless behavior requires separate measurement.

## Control Center and sender

The Racing handbrake supports direct holds and Touch steering slides. In Gyro it spans both pedal pads. Haptics are independent of pedal vibration. Simulation keeps its own digital mappings. Changing the cockpit or withdrawing the input owner cancels held controls.

At 500 Hz, an eligible change can wake the session sender up to 800 µs early. The next nominal slot remains at least 2 ms after the previous nominal slot, and a send cannot be advanced to less than 1 ms after the prior completion. Movement already pending before eligibility can wait for the heartbeat. The sender always checks current authority and original freshness before sending.

Use Connection details for pairing and transport failures. Advanced & Diagnostics includes input resets and pause history. The preview application ID remains `com.drivebench.controller.preview`. A signed upgrade requires the same certificate as the installed application.
