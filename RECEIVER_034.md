# Windows Receiver0.3.4 — automatic output recovery and original pause reasons

Use installed Android Preview **0.3.3** and existing driver. This is a PC-only update.

## Evidence and limits

User confirms Restart controller restores the missing Resume button. Pauses still occur; screenshot1000051234.png displays Waiting for the PC controller to confirm neutral. Source inspection and a failing-before/passing-after test show that0.3.3 could substitute that readiness message for the original stop cause before phone acknowledgement. The screenshot cannot identify the underlying physical pause trigger. This update corrects reporting and automates the confirmed recovery path; it does not promise to eliminate genuine source/feedback gaps.

## Recovery plan and implementation

- Keep the first latched failure reason during neutral acknowledgement, output unavailability and process recovery. A new explicit Resume clears that fault only after normal arming checks.
- Poll output availability every existing100ms UI refresh. A controller must be unavailable continuously for at least1second and network admission must be released before automatic restart can begin. Brief neutral transitions need no restart.
- Serialize startup, manual and automatic replacement. Detach/disarm old output, dispose it, start a fresh process and wait up to2seconds for its neutral epoch after startup. Pairing/TLS/UDP stay alive; initial output-start failure can be retried while pairing remains available.
- Permit at most2 automatic attempts. An additional attempt needs30seconds of observed healthy operation to reset the budget, or an explicit manual restart. Persistent failures open the circuit; no endless process churn.
- Never restart while the receiver still allows driving. Never restore old held controls. After recovery, tap Resume and make fresh contacts. Cancel and serialize cleanup on window close.

The1second/2second/30second values govern recovery and readiness only. They do not extend the100ms source/host input deadlines,150ms output-progress watchdog, phone health thresholds, packet-age or clock/authentication checks. The user explicitly authorized automatic restart this turn, superseding the earlier manual-only project restriction.

## Install

1. Close the PC receiver. Extract **drivebench-wifi-windows-x64-0.3.4.zip** and copy **all files into the existing receiver folder**, replacing previous files. Keep executable path/firewall permission.
2. Open DriveBench.Receiver.exe and verify **0.3.4**. Start/pair with unchanged phone **0.3.3**. If output stalls, let the PC restore it automatically.
3. When Resume is available, tap it. Start LFS after the controller is ready. Replacing a controller can require a running game to refresh its device list.
4. If driving pauses again, read the retained pause reason. The previous neutral-wait screenshot could not establish whether it was the same source-expiry cause. This update makes the first reported cause available without another old driver/network test.

**59 network checks pass.** Native automatic recovery and driving stability on this PC remain to be observed. Read RECEIVER_034_BUILD_VERIFICATION.md for test boundaries.
