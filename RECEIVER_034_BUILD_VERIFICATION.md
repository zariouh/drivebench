# Receiver0.3.4 verification

1 November2026, Africa/Casablanca. Installed phone Preview0.3.3 unchanged.

The user confirms manual recovery works and explicitly authorizes automatic recovery. Screenshot1000051234.png shows a neutral-readiness message after a driving pause. A regression against0.3.3 reproduces source-expiry reason replacement by neutral-wait status (expected FAIL/exit134). With first-fault precedence, both receiver view and authenticated control acknowledgement retain Input source deadline expired while ready remains false. The test does not diagnose this user's original physical trigger.

## Completed

- Network build: zero warnings/errors.
- Completed standalone network suite: **59 pass**, including all earlier46 plus8 deterministic recovery-policy checks,1 policy-triggered loopback replacement check,2 reason/readiness checks and2 atomic arm/detach boundary checks.
- Policy verifies transient wait suppression,1second sustained released unavailability, single-flight across manual/auto, refusal while network remains armed, two-attempt cap, persistent-failure circuit,30second healthy budget reset and shutdown rejection.
- Integration uses real HostConnection/InputLease over TCP duplex, pinned TLS and authenticated UDP. A pre-pair output-progress failure still allows pairing; policy requests recovery without a button press. Output replacement preserves session, stays neutral and needs new explicit Resume before throttle reaches the replacement bridge.
- Existing stale UI, source deadline, genuine silence, feedback-stall isolation, replay, EOF, reconnect and consumed-token checks remain passing.
- Self-contained Windowsx64 WPF publish succeeds, published Transport matches the tested assembly, PE x64/runtime10.0.14/client-baseline/ZIP CRC/all file digests checked during packaging. Required Channels and WPF files retained. Known stray runtime publish temporary file excluded.

## Limits

No native Windows WPF/timer/button/process/ViGEm re-enumeration or physical phone/game run of0.3.4 occurred here. The test exercises policy and loopback replacement, not the actual WPF dispatcher or installed driver. XAML compiles; no native Windows visual render available. Earlier Linux named-pipe test was blocked by SocketException13 and not rerun. Core/output-Host/Android implementations unchanged; previous21 core checks remain applicable baseline, not a new execution. No Android build/APK/permission change, no WifiLock, no new GitHub repository or Actions run.

Underlying physical driving pauses remain open. Preserving their first reason is necessary because0.3.3 could hide it. Automatic recovery handles output unavailability; it does not widen input leases or automatically resume driving. Recovery may re-enumerate the controller in games; start LFS after readiness or refresh its devices if needed.

Evidence: verification/wifi-0.3.4 includes old sources, before-build/expected failure, after build/completed-run record, user evidence and publish/package validation.

Final review added an atomic receiver-lock recheck/detach. A stale released UI observation cannot cause automatic replacement if Resume has since armed. On released recovery, output becomes unavailable before concurrent arm admission can proceed. Both cases pass. The WPF neutral wait also accepts a valid Resume that wins after neutral acknowledgement, rather than treating its Armed host state as another neutral failure.
