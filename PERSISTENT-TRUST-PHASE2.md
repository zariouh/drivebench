# Phase 2 — Persistent authenticated reconnect

Receiver 0.3.21, Android Preview 0.3.35 (code 38), unchanged Output Host 0.3.20.
Baseline: Windows 9fd511f0ae573f156ce5a0934c55cf9e5770badf; Android 2f493acda458706390c611307fbc18e4b56f5cae.
Work is isolated on `feat/persistent-trust` in each repository. Network discovery is excluded.

## Credential storage

Windows creates a P-256 TLS identity once and stores its private PFX plus up to 32 independently generated phone IDs/secrets in `%LOCALAPPDATA%\DriveBench\trust\trusted-devices.bin`. The whole version-2 document is protected using current-user DPAPI, with UI forbidden; it is not machine-wide protection. Atomic replacement follows an encrypted temporary write and flush. An exclusive installation file lease prevents two receivers from updating the same store. A corrupt, incompatible, or undecryptable store fails closed; it is never silently regenerated. Different folders running under the same Windows user share this installation identity. A second Windows account has independent trust.

Android stores only the most recently paired PC, in app-private, no-backup `trusted-pc-v2.bin`. AES-256-GCM uses a non-exportable Android Keystore key, a fresh IV, an authentication tag, and schema-associated data. AtomicFile protects committed writes. Records contain the QR-verified certificate pin, local IPv4 endpoint, issued phone ID and reconnect secret. No plaintext SharedPreferences, credential logging, cloud upload, new permissions, or dependencies are introduced. Keystore hardware backing is device/provider dependent; it has not been measured here.

An unreadable Android record is not trusted. Only a fresh, successfully authenticated QR enrollment may explicitly replace unreadable local trust. A normal reconnect cannot reset a key or replace a pin. Windows never resets its installation identity automatically on a decryption error.

QR invitations remain explicitly created, 60-second, single-use authorizations. Long-term credentials have no new implicit time extension or heartbeat. They remain valid until explicit revocation or loss of installation keys. The existing TLS certificate validity check remains enforced; the stable certificate retains its one-year validity. There is no silent certificate rotation or pin substitution. Certificate expiry requires explicit identity renewal and QR pairing; automatic renewal is outside this phase.

## Authentication extension

Control framing remains version 1, recovery version 4. UDP packets, keys, input epochs and safety policies are unchanged. Persistent authentication is explicitly negotiated by `auth: 2`.

1. A freshly scanned QR uses the existing pinned TLS handshake and invitation token with `resume: false, auth: 2`.
2. Under the existing admission gate, the Receiver rechecks active-session exclusion and invitation expiry. It persists a new random 32-byte phone ID and independent 32-byte secret, consumes the QR and creates a new disarmed traffic session. Welcome adds `auth: 2` and `device`; `credential` carries the secret only for this enrollment over pinned TLS.
3. Reconnect sends `resume: true, auth: 2, device`, with an empty token. The Receiver issues a fresh random 32-byte nonce on that TLS connection. Android answers with an unpadded base64url HMAC-SHA256 proof.
4. HMAC key: decoded 32-byte reconnect secret. UTF-8 message: `DriveBench reconnect v2\n{lowercase certificate SHA-256 pin}\n{device ID}\n{nonce}`. No trailing newline. A shared fixed test vector is checked in C# and Kotlin.
5. The Receiver rechecks revocation and single-active-controller exclusion while verifying the proof in the existing gate. The challenge uses the existing 30-second authentication timeout. It then creates new session/traffic keys and starts disarmed. A reconnect welcome does not resend the secret.

A recorded proof cannot authenticate against a fresh nonce. TLS pin verification and validity checks precede all credential use. Stop, neutral proof, explicit Resume, source expiration, automatic recovery, and completed-output watchdog behavior remain on their existing paths.

Legacy Android clients may still QR-pair with the new Receiver using their existing memory-only credential. The new Android client requires auth 2 before saving trust; it fails safely against an old Receiver instead of pretending pairing will persist. Old process-memory credentials are not migrated: one final QR scan is required with both updated apps. Unknown authentication versions are rejected without consuming a QR.

## User actions and lifecycle

- Start Receiver normally. Scan **New pairing QR** once. Tap **Resume** separately when ready to drive.
- After either app or Windows restarts, start Receiver and use Android **Reconnect**. No QR or approval dialog is required while saved trust and the endpoint remain valid.
- If DHCP changes the PC's address, Android **Change PC address** accepts a local numeric IPv4 address while retaining the original pin, ID and secret. This is manual endpoint editing, not discovery. An impersonator at that address fails pin verification.
- Windows **Forget trusted phones** revokes all saved phones, cancels an outstanding invitation and preserves the PC's TLS identity. It is refused while a phone is active, preventing accidental interruption.
- Android **Forget saved PC** removes that phone's local record/key. For security revocation on the PC, also use the Windows action. Disconnecting, stopping, creating another QR and restarting do not revoke other persistently trusted phones.
- Multiple phones can be enrolled independently, but exactly one may control an active session. A competing persistent reconnect cannot disarm or replace a driving phone.

## Regression commands

From Windows source root, with .NET 10 available:

```sh
dotnet build tests/DriveBench.NetworkTests
dotnet run --project tests/DriveBench.NetworkTests --no-build -- --persistent-trust
dotnet run --project tests/DriveBench.NetworkTests --no-build -- --pairing
dotnet run --project tests/DriveBench.NetworkTests --no-build
dotnet run --project tests/DriveBench.NetworkTests --no-build -- --reconnect-lifecycle
dotnet run --project tests/DriveBench.NetworkTests --no-build -- --idle-ipc
dotnet run --project tests/DriveBench.NetworkTests --no-build -- --worker-priority-check
dotnet run --project tests/DriveBench.NetworkTests --no-build -- --worker-checkpoint
dotnet run --project tests/DriveBench.NetworkTests --no-build -- --status-delivery
dotnet run --project tests/DriveBench.Tests
```

From Android source `android/`, using the existing Preview signing identity:

```sh
sh gradlew --offline --no-daemon -PdrivebenchFlightRecorder=false :app:assembleDebug :app:testDebugUnitTest
sh gradlew --offline --no-daemon -PdrivebenchFlightRecorder=false :app:lintDebug
```

Linux test builds require `-p:EnableWindowsTargeting=false` for the pure transport/core fixtures. Transport tests use real loopback TCP/TLS/authenticated UDP, with simulated controller output. Store encryption is injected AES-GCM for those tests; native Windows DPAPI, Schannel, Android Keystore, actual OS reboots and Wi-Fi address changes require device validation. JVM AES-GCM tests exercise the production record cipher with a software test key. Android AtomicFile and Keystore are not emulated by those tests.

## Physical acceptance and rollback

Pair once, verify disarmed state, then drive only after Resume. Stop/disconnect; restart Android and reconnect. Repeat after restarting Receiver, then after restarting Windows. Each reconnect must remain disarmed until fresh neutral acknowledgment and explicit Resume. For a changed PC address use the address action; a different PC/certificate must be rejected. Enroll another phone only after disconnecting the first. A reconnect attempt from it while the first is driving must fail without changing the active controls. Disconnect, revoke on Windows and verify saved reconnect is rejected; a new QR may enroll again.

Keep the previous APK, Windows folder and source commits intact. Windows rollback uses the old executable folder and retains (but ignores) the new protected store. Android code 38 is an upgrade from code 37 with the same application ID/signing identity; ordinary Android installers reject a downgrade. To retain app settings on rollback, rebuild the previous source with a higher version code and the same signing certificate. Uninstalling permits the old APK but removes app-private settings and Keystore trust, requiring QR pairing. Never copy unprotected keys or disable Windows security settings.
