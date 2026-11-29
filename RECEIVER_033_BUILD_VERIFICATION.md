# Receiver 0.3.3 build verification

Date: 1 November 2026, Africa/Casablanca. Compatible installed phone: Preview 0.3.3, unchanged.

## Observed and inferred

User supplied 1000051228.jpg (pair approval), 1000051226.jpg (Receiver 0.3.2, Clock ready, Received 3011, Applied 0, tap Resume) and 1000051225.png (Android WAITING disabled, tap Resume message). They report this also occurred on 0.3.1 and now survives app/receiver reopening. The source suggests ready=false is withholding Resume. These images do not identify the physical output-process blocker. They do not show that the preceding intermittent-pause fix worked or failed while driving.

## Changes

HostConnection exposes an atomic availability/reason snapshot and retains its fatal failure cause. RemoteReceiver uses availability consistently for PC view and TLS ack; an unavailable output no longer advertises tap Resume. OutputSlot serializes output replacement and prevents forwarding to a detached host. The WPF Restart controller action disarms input, detaches/disposes the old process, starts a fresh process and neutral handshake, then requires explicit phone Resume. Pairing and TLS/UDP session survive. Startup/restart/close are serialized and cancellation-aware. No automatic recovery of held input, relaxed timeouts or Android changes.

## Completed checks

- 46 network checks PASS in a completed standalone run (exit 0), including all previous 41.
- New regression deliberately stops status progress in a real HostConnection/real InputLease loopback harness before pairing. The 150 ms watchdog latches failure; pinned TLS and authenticated UDP still pair, synchronize and advance neutral sequences. Both PC view and phone ack report Restart controller, ready=false; an arm request is denied. Replacing the output preserves session, stays neutral, and only a new Resume allows fresh throttle to reach the replacement bridge.
- Self-contained win-x64 WPF publish succeeds. Published Transport equals the tested assembly. Package PE x64, required runtime files, original ViGEm client, ZIP CRC and per-file SHA256 checked.
- Core/output-Host implementations are unchanged; prior 21 core checks remain the applicable baseline, not newly claimed executions. Android source/APK unchanged; no Android build claimed.

The bridge harness uses TCP duplex streams, not native Windows named pipes or an installed driver. Prior Linux named-pipe SocketException 13 remains an environment limitation and was not rerun. Native Windows WPF/button/process/driver replacement, Android rendering and physical recovery still require user observation. UI layout was compiled and inspected in XAML only; no Windows screenshot/render was available. Driver re-enumeration may require refreshing a running game's controller list. No GitHub repo/Actions run exists.

Evidence under verification/wifi-0.3.3: old source snapshots, user transcription, network build and completed-run record, Windows publish, packaging validation. An earlier redirected network-checks.log ends early; it is explicitly a partial capture, superseded by the completed standalone terminal run ending 46 network checks passed.
