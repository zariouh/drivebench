# DriveBench Wi-Fi setup

## Connect by USB

1. Plug the **controller phone directly into the gaming PC** with a USB data cable. On the phone, open Android’s Hotspot & tethering settings and turn on **USB tethering**. Wait for Windows to show a new network adapter.
2. Start DriveBench Receiver 0.3.34 or newer. Select **USB**, select the adapter that appeared when tethering was enabled, then click **Start receiver**. Use **Refresh** if it is still obtaining an address.
3. Open DriveBench 0.3.58 or newer on the phone. Tap **Connect → Connection: Wi-Fi → USB**. On the PC, click **New pairing QR**. Scan it on the phone. If this PC already has a saved USB address, tap its saved entry instead. Use a fresh USB QR when Android assigns a different address after reconnecting the cable.
4. Close the connection panel and keep the controls neutral until driving activates. Check that the Android connection panel and Receiver both say **USB**. To switch back to Wi-Fi, disconnect on Android, reopen Receiver in **Wi-Fi / LAN** mode and select **Wi-Fi** in Android’s connection panel.

USB uses Android’s built-in tethering and Windows’ USB network driver (typically RNDIS or NCM). It works with private IPv4 addresses and needs a phone that allows ordinary apps to bind to its tethering interface. USB requires Android 10 or newer plus kernel support for unprivileged `SO_BINDTOIFINDEX`. Android and vendor restrictions can prevent tethering without an upstream connection or limit the socket binding. If the Android interface or Windows USB adapter is missing, check the cable, tethering settings and Windows Device Manager. USB mode fails if either side cannot apply the dedicated interface binding.

Windows Firewall may classify this link as Public. If inbound connections are blocked, allow DriveBench.Receiver.exe TCP 49174 and UDP 49173 on **that adapter and local subnet** using the current firewall profile. Keep the firewall enabled and avoid a broad rule or disabled firewall. Phones still authenticate using the Receiver’s certificate and saved trust.

For the wired baseline, disable Wi-Fi on the controller phone and gaming PC and check that tethering stays enabled. The local DriveBench link itself requires no internet. Receiver stops its USB listeners on adapter loss. Restore tethering and reopen Receiver in USB mode before reconnecting.

## Connect by Wi-Fi

Install DriveBench Android Preview 0.3.55 with Windows Receiver 0.3.32 and Host 0.3.25. Download the signed APK and Windows ZIP from the same GitHub Release. Extract the whole Windows ZIP into a new folder and launch `DriveBench.Receiver.exe` there. The Receiver uses the installed ViGEmBus driver for Xbox output.

1. Put both devices on the same local Wi-Fi network. Select your Windows Wi-Fi adapter in DriveBench, click **Start receiver**, and allow access on Private networks if Windows prompts.
2. Click **New pairing QR** on Windows. Tap **Connect** on the phone and scan the QR. The QR is time-limited. Later, select the saved PC to reconnect.
3. Keep controls neutral while both sides synchronize. In Gyro mode, center the phone if prompted. Driving becomes available automatically after the Receiver confirms readiness and fresh neutral input.
4. In the game, bind steering and pedals using its controller settings. Tap the cockpit's two-bar icon when assigning Xbox Start/Menu. Use the game's Pause binding if it exposes one for controllers.
5. Home and screen-off keep the connection. Returning restores controls after a fresh safety check. Swipe DriveBench out of Recents or choose **Disconnect** to end the session. If the app reports a terminal fault, follow the reason and reconnect when ready.

Use Touch steering if motion input is unavailable. With brake priority enabled, bring throttle back to its starting dot or lift and retouch after braking. In games that expose the Xbox controller through a combined DirectInput trigger axis, both pedals share that axis.

For connection problems, check the selected PC address, shared Wi-Fi, and Windows Private-network permission. Guest networks can isolate devices. Default ports are TCP 49174 and UDP 49173. Use **Connect → Connection details** to inspect the failure and Wi-Fi lock request.

## Renew the Receiver pairing identity

Receiver warns within 30 days of expiry. When the phone is disconnected, open **Trusted devices → Renew pairing identity**. Confirm that every previously trusted phone will need to scan a fresh QR. Close the panel and scan the new QR. Remove obsolete saved entries on the phones if they are no longer needed. A failed write leaves the committed identity and phone registry in place. Check the Windows date if the displayed expiry is unexpected. This action affects local pairing credentials only.

## Windows controller status

**Submitted** shows the latest report sent to the virtual backend. **Controller output verified** means XInput returned the expected state. When XInput cannot find or read the controller, the Receiver shows **Verifying controller output** during the initial grace period, then **Controller verification unavailable**. **Controller output problem** means Windows successfully read a different state for at least 500 ms. These observations do not change control activation or watchdog behavior. The diagnostics retain the status transitions, actual report when observed, and native error when available. For a control interruption, open `LATENCY-CAPTURE.md` in the Windows ZIP.
