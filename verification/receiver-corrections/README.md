# DriveBench 0.3.47 correction report

Baseline Receiver 0.3.46 and Host 0.3.33 at `a88dc4a961336ae59f455c9cdf1a9876b8b77b59`. The existing phone was running Android 0.3.61-phase6. The correction branch is `integration/receiver-ui-corrections`.

| Confirmed defect or evidence | Correction | Verification boundary |
| --- | --- | --- |
| The phone reached TCP connect and timed out before TLS. The Windows export reported an unset bound-adapter field. The photographed base IPv6 address differs from the destination in the phone log. The records cannot be synchronized. | USB loss schedules recovery of the verified remembered adapter, then retires the old session and workers before preparing a replacement. Link-local scope comes from each machine's current interface. The new Android client authenticates the address and port received on that USB link with a fresh nonce and the existing saved credential. It still checks the certificate pin and saved-trust challenge before storing the endpoint. | Same-address recovery and saved identity are covered by the Windows socket lifecycle test. Changed address/index selection and proof validation are covered by deterministic tests. The reported physical failure and real USB multicast forwarding remain unverified. |
| A Pair another phone click could finish after listing adapters without creating an invitation. An expired invitation could hide its own recovery action. | Keep the pairing action through a successful scan or deliberate selection. Renew on the pairing page, with current eligibility and a direct USB recovery path. | Live WPF and pairing protocol checks cover actual invitations, cancellation, renewal, consumption and ownership. |
| The saved list consulted only a live Receiver. | When stopped, read the committed, user-protected file without obtaining a second writer lease. Distinguish unreadable data from an empty list. Matching names get identity suffixes. Long lists retain full reach through local page controls. | Fixture and protected store checks. The legacy entries in the user's private store were not examined or changed. |
| A server could save a random enrolment before the phone had durably saved the welcome. The supplied reconnect failure never reached enrollment. | New Android builds propose stable, separately derived per-PC enrollment credentials on fresh invitations. After a lost welcome or failed save, another valid invitation can reuse the existing matching credential. A conflicting credential is rejected. Old clients continue using the original enrolment path. | Store tests cover reuse, conflict rejection and distinct same-name phones. On-device Keystore and interrupted persistence remain hardware validation items. |
| The photos show oversized content, a pale navigation popup, a banner covering actions, and diagnostics below the fold. | Smaller shared typography and controls within the approved composition, native maximize disabled, inline banners, themed tooltips only for icon navigation, and a full-width padded quiet-action highlight. Technical details move into an owned dialog. | Actual Windows WPF captures and bounds in the linked verification run. Accessibility on constrained screens retains a scroll fallback. |
| The controller preview refreshed with main status at 10 Hz and rounded its geometry. | A separate timer targets 60 Hz only on the visible connected preview. Each read uses an independent mailbox view and the latest valid completed status for the current Host and epoch. Meter positions use unrounded axis values. The preview does not issue XInput reads. | Native lifecycle checks exercise schedule, minimize and secondary-page behavior. The target is a schedule, and actual visual cadence and responsiveness remain unmeasured. |
| Recording-off export used cached controller text and omitted lifecycle context. Android used “awaiting interface” after binding and described reconnect timeout as pairing. | The Windows export includes live listener ownership, separate input and readback states, and bounded sanitized failure events with attempt, adapter, address and clock context. Android logs its selected interface, TCP destination and failed operation and stage. | Native test checks the recording-off summary and redaction. Android unit tests cover saved endpoint provenance and rejected tampering. |

## Compatibility and rollback

Receiver 0.3.47 works with the existing Android APK when the saved endpoint remains reachable. Use the signed Android 0.3.62-usb companion to recover a changed endpoint without scanning again. This is an in-place update for the existing Preview app and uses its signing identity and saved-data format.

For Windows rollback, close Receiver and open `DriveBench.exe` from a separate extraction of Receiver 0.3.46. If reverting Android, install the signed 0.3.61-phase6 restoration APK over the candidate. Its version code is 67 so Android accepts it over the candidate's 66 and keeps app data. A subsequent upgrade will require an APK with a higher version code.

[Previous Windows package](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.46/DriveBench-Windows-Receiver-0.3.46-Host-0.3.33-x64.zip)

## Physical check

1. Extract the new Windows ZIP separately, open `DriveBench.exe`, and install the companion APK over the existing Preview app.
2. Connect over direct USB using the saved PC. Open the connected preview and exercise steering, pedals and Menu. Minimize, restore, and verify that driving continues.
3. Disable USB tethering or remove the cable. Reconnect and reenable tethering. Confirm that the Receiver listens again and the saved PC reconnects without a new QR. A changed IP address is especially useful for this check.
4. Open Saved phones and confirm the same phone remains a single existing entry. Check the Diagnostics export after a failed attempt if one occurs.

Automated latency regression testing, comparisons and profiling were intentionally omitted at the user's request. Performance was not measured for this candidate.

## USB scope and failure handling

The companion uses a bounded UDP query on port 49176 over the selected tethering interface. The Receiver checks the packet's interface, destination group and on-link source before answering. The response authenticates the address bytes, port and nonce using the saved credential. The phone checks that the authenticated address matches the packet source and stays inside its selected USB scope. The existing pinned TCP/TLS and saved-device challenge remain authoritative. If discovery is unavailable, the phone can still use a saved endpoint reachable on the selected interface. USB multicast and Windows firewall behavior on the target PC are physical checks.

During automatic preparation, the stable Windows adapter ID and saved address family must resolve to an unambiguous current binding. The instance is retired before the replacement is started. A manually stopped listener stays stopped until the user explicitly prepares it again. Discovery is scoped to the Receiver's active USB listener and retires with it.

Windows connection history includes the listener attempt, transport, adapter ID, local address, port, and safe exception type and code. TLS and control-stage failures use the owning listener's separate bounded history. The Android export owns the saved remote destination and pre-TLS failure stage. The two exports identify their clock domains separately.

## Native visual evidence

[Native view overview](Receiver-Visual-Overview.png) · [Before and after](Receiver-Before-and-After.png) · [Updated design system](https://github.com/zariouh/drivebench/blob/integration/receiver-ui-corrections/docs/RECEIVER-DESIGN-SYSTEM.md)

The full-size reference fixture checks the approved composition at 1280 × 820 DIP. The 1040 × 720 DIP fixture covers Connection, pairing, Settings and Diagnostics. The enlarged-text fixture checks that pairing actions remain reachable with the constrained-display scroll fallback. The Windows system commands verify minimize and restore and attempt to maximize and double-click the caption. Native captures are controlled states. They preserve the privacy of the supplied physical photographs and logs.

## Verification records

Candidate Windows Receiver 0.3.47, Host 0.3.33 and Android companion 0.3.62-usb share source `b14034b5aa2324fb7accd4cae56efebd738508d7`. The Android restoration build uses the published Phase 6 source `b435afc764fee52226bbfebc350828d48e1579bf`.

| Check | Result | Scope |
| --- | --- | --- |
| Native layout | PASS | 69 captures. Normal workspace fit in dark and light at 1280 × 820 DIP, plus explicitly checked views at 1040 × 720 DIP. |
| Authentication and USB lifecycle | PASS | Existing pinned TLS, saved challenge/response, ownership and same-address saved reconnect after listener retirement, plus deterministic changed address/index and authenticated endpoint proof cases. The Windows USB lifecycle uses a controlled Winsock interface. |
| Android package | PASS | 356 unit tests and lint. Verified non-debuggable Preview app and existing signer for the companion and restoration package. |
| Windows lifecycle | PASS | Windows build and normal portable startup checks, precise-wait cancellation/fallback, watchdog checks, 600 IPv4 and IPv6 UDP retirement cycles, pairing and Host recovery regressions. |
| Physical USB and in-place Android hardware upgrade | NOT RUN | Scoped multicast forwarding, cable/tether interruption, actual changed-interface recovery and the stored app data on the phone require the physical check. |
| Physical ViGEm responsiveness | NOT RUN | The preview functional tests exercise scheduling, lifecycle and controlled values. |
| Automated latency and performance testing | NOT RUN | Explicitly omitted for this candidate. |

[Exact-source verification run](https://github.com/zariouh/drivebench/actions/runs/47920424836) · [Native visual job](https://github.com/zariouh/drivebench/actions/runs/47920424836/job/146981621674) · [Android build and signing job](https://github.com/zariouh/drivebench/actions/runs/47920424836/job/146981621275)

The exact-source extracted-package job passed first launch, recording start and stop restarts, remembered listener startup and explicit Stop. The live WPF check exercised a real authenticated session through the packaged dry-run Host, pairing creation, renewal and cancellation, 60 Hz preview scheduling and suspension, and recording-off diagnostics redaction. [Packaged functional results](https://github.com/zariouh/drivebench/actions/runs/47920424836/job/146984743606)

[Windows and Android prerelease assets](https://github.com/zariouh/drivebench/releases/tag/windows-receiver-corrections-v0.3.47)

The published ZIP matches the candidate ZIP exercised by the extracted-package tests. Its SHA-256 is `970ff897d31220489c0a828a7d3b0cd7c49308c3559688e1c69a184a42f176ad`. All 433 internal file digests and 69 downloadable screenshot bytes were verified. Independent checks on the downloaded APKs confirmed the same Preview application ID and signing certificate, with version codes 66 and 67. [Checksums](https://github.com/zariouh/drivebench/releases/download/windows-receiver-corrections-v0.3.47/SHA256SUMS.txt) · [Publication workflow](https://github.com/zariouh/drivebench/actions/runs/47921657355)
