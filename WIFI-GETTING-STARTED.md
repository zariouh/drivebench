# DriveBench Wi-Fi setup

## Start DriveBench on Windows

Extract the complete ZIP and double-click **DriveBench.exe**. The Windows x64 package includes its .NET and WPF runtime. The Receiver starts the output Host using the files in `app/`. Use your existing DriveBench Android 0.3.61-phase6 or 0.3.60-minimal APK.

Xbox output requires the ViGEmBus system driver. Keep a working installation. If the Receiver reports a missing or incompatible driver, use the official signed installer and reopen DriveBench after Windows finishes the installation. DriveBench starts as your normal Windows user. Windows may request elevation for the driver installer or the optional Packet Monitor capture. [Official ViGEmBus releases](https://github.com/nefarius/ViGEmBus/releases)

When upgrading, close DriveBench and extract the new ZIP into a new folder. The application folder holds executables, dependencies and guides. The Receiver identity, encrypted phone trust and diagnostic history stay under `%LOCALAPPDATA%\DriveBench`. The Android app keeps its saved PCs and preferences in its application data. Windows Firewall rules may need to point to the new extracted application path.

## Connect by USB

1. Plug the **controller phone directly into the gaming PC** with a USB data cable. On the phone, open Android’s Hotspot & tethering settings and turn on **USB tethering**. Wait for Windows to show a new network adapter.
2. Open **DriveBench.exe** and select **Direct USB**. If more than one address is offered, choose the **IPv6 link-local** entry for the tethering adapter when available. Use **Check again** if it is still obtaining an address.
3. On the phone, tap **Connect** and choose **USB**. For a new pairing, choose **Pair a phone** on Windows and scan its code. For a saved pairing, select the existing entry on the phone when Receiver is listening. Receiver automatically prepares a remembered USB connection when that adapter is available. Use a fresh USB QR if the phone’s saved address is no longer usable. The same Receiver identity preserves existing trust and the remembered Wi-Fi address.
4. Close the phone’s connection panel and keep the controls neutral until driving activates. Check that the Android connection panel and Receiver both show **USB**. To change transport use **Settings → Connection settings** on Windows, then select the corresponding transport on Android.

USB uses Android’s built-in tethering and Windows’ USB network driver, typically RNDIS or NCM. IPv6 link-local works when both systems provision a link-local address on the tether adapter. Its scope pins traffic to that interface. If the IPv6 entry is missing, check that IPv6 is enabled on the Windows USB adapter. The IPv4 entry requires a matching public Android USB Network or Android 10 and later with support for unprivileged `SO_BINDTOIFINDEX`. A phone or carrier may constrain offline tethering. A ZIP export after failure records which binding mechanism and socket failed.

Windows Firewall may classify this link as Public. If inbound connections are blocked, allow `app/DriveBench.Receiver.exe` TCP 49174 and UDP 49173 on **that adapter and local subnet** using the current firewall profile. Keep the firewall enabled and avoid a broad rule or disabled firewall. Phones still authenticate using the Receiver’s certificate and saved trust.

For the wired baseline, disable Wi-Fi on the controller phone and gaming PC and check that tethering stays enabled. The local DriveBench link itself requires no internet. Receiver stops its USB listeners on adapter loss. Restore tethering, then use **Check connection** and apply the USB connection again before reconnecting.

## Connect by Wi-Fi

Open **DriveBench.exe** and select **Wi-Fi / local network** on the Receiver. On Android, select **Wi-Fi** in the connection panel.

1. Put the phone and PC on the same network or hotspot. The PC can use Ethernet. If asked, select the Windows adapter connected to that network. DriveBench prepares a single eligible interface on Public, Private and Domain profiles. Windows firewall and enterprise rules still apply.
2. Choose **Pair a phone** on Windows. Tap **Connect** on the phone and scan the time-limited QR. On later launches, Receiver prepares a valid remembered connection automatically. Select the saved PC on the phone to reconnect.
3. Keep controls neutral while both sides synchronize. In Gyro mode, center the phone if prompted. Driving becomes available automatically after the Receiver confirms readiness and fresh neutral input.
4. In the game, bind steering and pedals using its controller settings. Tap the cockpit's two-bar icon when assigning Xbox Start/Menu. Use the game's Pause binding if it exposes one for controllers.
5. Home and screen-off keep the connection. Returning restores controls after a fresh safety check. Swipe DriveBench out of Recents or choose **Disconnect** to end the session. If the app reports a terminal fault, follow the reason and reconnect when ready.

Use Touch steering if motion input is unavailable. With brake priority enabled, bring throttle back to its starting dot or lift and retouch after braking. In games that expose the Xbox controller through a combined DirectInput trigger axis, both pedals share that axis.

For connection problems, check the selected PC address, shared Wi-Fi, and Windows firewall access on that local subnet. Guest networks can isolate devices. Default ports are TCP 49174 and UDP 49173. Use **Connect → Connection details** to inspect the failure and Wi-Fi lock request.

## Renew the Receiver pairing identity

While Receiver is listening and the phone is disconnected, open **Settings → Saved phones → Renew pairing identity**. Every previously trusted phone will need to scan a fresh QR. A failed write leaves the committed identity and phone registry in place. Check the Windows date if the displayed expiry is unexpected.

## Windows controller status

**Controls active** means automatic activation has granted movement authority. **Controller output verified** means XInput returned the expected state. **Controller verification unavailable** means Windows could not obtain a suitable observation. **Controller output mismatch** means Windows read a different state for at least 500 ms. Open **Check controls** to see a current Windows observation when available. Open **Help & diagnostics** to retry an unavailable controller, export a Windows summary, or start compact timing recording. See `docs/WINDOWS-ARCHITECTURE.md` in the portable ZIP.
