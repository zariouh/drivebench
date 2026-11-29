# Android 0.3.1 — Wi-Fi selection and pairing-state correction

**Date:** 31 October 2026, Africa/Casablanca. **Compatible PC receiver:** existing Wi-Fi Receiver 0.3.0. No Windows binary, driver, wire protocol, sensor algorithm or output-lease change is included in this patch.

## Observed failure and cause

The user confirms that both devices are on the same Wi-Fi. Android screenshots show LOCAL CONTROLS, then the message “Connect the phone to the same Wi-Fi as the PC”; the receiver still displays an unused pairing QR. This exact Android message is emitted by 0.3.0's early check of **ConnectivityManager.activeNetwork** and its capabilities, before any PC socket/handshake is attempted. That check confuses the default data network with available local Wi-Fi. The screenshots establish the failing gate; they do not establish whether the default route was cellular, VPN, null, or a capability-query race. Do not state one of those as an observed cause.

The same screenshots demonstrate that the Android 0.3.0 app was installed and renders natively in landscape on the user's phone. They do not show a successful network session, actual sensor orientation or in-game phone control.

## Correction

- Observe available Wi-Fi with a passive Wi-Fi-specific network callback rather than a default-network callback. A default-network change alone no longer represents loss of the selected Wi-Fi connection.
- Select among framework-visible Wi-Fi networks using a bounded worker-side wait, preferring an IPv4 subnet matching the scanned PC address, then a default Wi-Fi candidate. Internet capability/validation is not a requirement. Mobile/VPN candidates are not used as silent fallbacks.
- Bind TCP and UDP to the chosen Wi-Fi network. Only these controller sockets are bound; process-wide networking is unchanged. Existing pin verification, authentication, source freshness and deliberate re-arm remain intact.
- Cancel pending selection when disconnected or backgrounded, and prevent an obsolete worker from taking ownership of a new attempt.
- Show distinct connection/PC-approval stages and preserve failures when controls are paused or the app is backgrounded. A failure is no longer overwritten by a generic “Tap Resume” hint.
- Start paused. Resume requires the PC connection, synchronization, ready output and fresh authenticated UDP feedback. It cannot enable disconnected local-only driving. Stop remains available while an active control request is running.
- Validate canonical dotted-decimal IPv4 text and create the UDP socket before network binding, while it is still unconnected.

## Executed verification

| Check | Result |
| --- | --- |
| assembleDebug | PASS |
| testDebugUnitTest | PASS: 21 tests, 0 failures/errors/skips (8 controls, 7 wire/pin/pair parsing, 6 connection/selection regression cases) |
| lintDebug | PASS: 0 errors, 16 warnings; no lint errors suppressed |
| APK signature | PASS: same development certificate as 0.2.0/0.3.0, allowing an in-place update |
| APK package/version | PASS: com.drivebench.controller, version 0.3.1, versionCode 4 |
| Minimum/target Android | API 26 / API 35 |
| ZIP CRC | PASS |
| Permissions | Unchanged: Internet/network state, optional-use camera and AndroidX internal signature permission |
| Real Realme/crDroid Wi-Fi behavior after this patch | NOT YET OBSERVED |

Regression cases cover a cellular default with available Wi-Fi; correct-subnet selection over another default Wi-Fi; refusal to fall back to cellular/VPN; CIDR/canonical IPv4 bounds; retaining a failure reason while paused and refusing disconnected Resume; and requiring both authenticated channels/output readiness while retaining Stop.

The first build identified an API-30-only request-builder convenience method; it was replaced with API-26-compatible capability removals before the final successful build. No new Android permission was added. The toolchain and dependencies are unchanged from Android 0.3.0.

## Delivered APK

- Filename: **drivebench-android-0.3.1.apk**
- Size: **4,630,174 bytes**
- SHA-256: `a5112745a0e163db27650f87caa0c72025c0e48f517940518234ee25dd2b6dc9`
- Signing certificate SHA-256: `1f10153263ca699c4a0f179eba5ff7cb131c05889d530401913ef47450c30bd6`

Install over the current app. Keep the existing Windows Receiver 0.3.0 open, choose New pairing QR, scan it, approve the phone on the PC, then Resume after it becomes available. No old PC diagnostic is requested. This corrects the identified software check; it is not a claim that subsequent TLS/UDP/driver stages have already passed on the physical devices.

Evidence is retained under `verification/android-0.3.1`. Prior 0.3.0 network tests and Windows execution limits remain historical evidence, not newly rerun checks. Android networking API references: https://developer.android.com/reference/android/net/ConnectivityManager and https://developer.android.com/reference/android/net/Network .
