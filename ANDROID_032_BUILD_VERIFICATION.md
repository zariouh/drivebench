# Android 0.3.2 — retain the actual pairing failure

**Date:** 31 October 2026, Africa/Casablanca. **PC compatibility:** existing Receiver 0.3.0. **Purpose:** expose the native cause of the still-failing physical connection. This build is not a claim that connectivity has been repaired.

## New physical observation

After installing 0.3.1, the user supplied `1000051199.png` (Library `libfile_ea7239e9cf048191a1be7f0f013ea9c3`). It shows NOT CONNECTED / CONNECT FIRST / PAUSED and “Connection interrupted. Tap Reconnect, or scan a new PC pairing QR.” The earlier same-Wi-Fi rejection is no longer the displayed failure. In the code, this generic message originates from the session setup catch after selecting a Wi-Fi candidate. It does not reveal the failed call or exception. No successful physical pairing is established and no firewall/VPN/driver cause is proven.

Android 15's official Network implementation was reviewed. Its supported `bindSocket(Socket)` path forces descriptor creation before binding, so the existing bare-socket call is not by itself evidence of an API misuse. Source: https://android.googlesource.com/platform/packages/modules/Connectivity/+/refs/heads/android15-release/framework/src/android/net/Network.java . This review does not establish what error occurred on the custom ROM. Do not invent a cause or blindly swap equivalent APIs.

## Change

The session records a step immediately before secure-context creation, Wi-Fi binding, TCP connect, secure wrapping/handshake, pairing send, PC approval, session decoding, UDP binding and ongoing input/control work. On failure the displayed message retains the step, native exception class and deepest cause text. Errors remain visible while paused/backgrounded. The heading shows the installed app version.

**Connect → Connection details → Copy** exposes a bounded in-memory report. It includes the scanned PC endpoint, default-route transport booleans, selected Wi-Fi IPv4 prefixes, explicit steps and scrubbed failure text. It does not log raw QR payloads, packets, bootstrap tokens or traffic keys. Long credential-like strings and pairing URIs are scrubbed. Reports are isolated per attempt, capped at 24 events/7,000 characters, and copied only by an explicit user action. Nothing is automatically uploaded. No new permission is requested.

There is no transport-policy, certificate-trust, HMAC, freshness, driver or Windows binary change. Unpaired controls remain paused; the output safety rules are unchanged. The underlying connection failure remains unresolved until the physical report is supplied.

## Verification

| Check | Actual result |
| --- | --- |
| assembleDebug | PASS |
| testDebugUnitTest | PASS: 25 tests, 0 failures/errors/skips |
| New report checks | 4: native binding cause/stage retained; QR/credential redaction; bounded history/exception size; new-attempt reset |
| Existing checks | 21 controls, wire/pin, Wi-Fi selection and presentation checks still pass |
| lintDebug | PASS: 0 errors, 16 warnings |
| Signature / ZIP CRC / package metadata | PASS |
| Version | 0.3.2, versionCode 5, minimum API 26 / target 35 |
| Signing | Same development certificate as earlier delivered APKs; updates in place |
| Actual physical failure capture in 0.3.2 | NOT YET OBSERVED |

APK **drivebench-android-0.3.2.apk**, **4,635,557 bytes**. SHA-256: `bff1ffeb5d7ac68eeb912b81faa52942ffac99bedffba5032b3bcc7d06b9d1cb`. Signing certificate SHA-256: `1f10153263ca699c4a0f179eba5ff7cb131c05889d530401913ef47450c30bd6`.

## Immediate action

Install only the updated APK. Keep Receiver 0.3.0, generate/scan a fresh QR, and approve the phone if the PC asks. When it fails, read the exact error at the bottom or choose Connect → Connection details → Copy and paste the report into the chat. The report is needed to choose the actual correction. Do not request old Windows slider/driver/LFS diagnostics or treat automated JVM checks as physical connection success.

Build, JVM XML, lint and APK validation evidence is under `verification/android-0.3.2`. The existing Windows/network verification remains historical and was not rerun for this Android-only reporting change.
