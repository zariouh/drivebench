# Windows Receiver 0.3.3 — paired but Resume unavailable

Keep installed Android Preview **0.3.3** and the existing driver.

The screenshots show approved pairing, Clock ready and increasing Received sequence on PC, while Android displays WAITING and a contradictory “tap Resume” message. The user also observed this on Receiver 0.3.1, before 0.3.2. This is distinct from the intermittent input-source expiry and does not establish its resolution.

The old receiver advertised the default tap-Resume message even when its separate output process was not ready. Android correctly denied arming using ready=false, but the reason did not identify that blocker. The update reports output availability before promising Resume, retains a process/watchdog failure across pairing, and adds **Restart controller** on PC. The exact physical cause of output unavailability (startup, neutral acknowledgement or a latched failure) is not established by screenshots.

## Install and recover

1. Close the receiver. Extract this ZIP and copy **all files into the existing receiver folder**, replacing previous files. Keep its executable path and existing firewall permission.
2. Open **DriveBench.Receiver.exe** and confirm title **0.3.3**. Start and pair with installed phone **0.3.3**.
3. If Resume remains unavailable, click **Restart controller** on PC once. This replaces only the output process, keeps the existing phone pairing and clock session, and waits for a new neutral handshake. The specific blocker now appears on both screens if it cannot become ready.
4. When phone RESUME is enabled, tap it and make fresh control touches. A replacement process never restores old held controls. If the game loses its controller after replacement, use its controller refresh/restart; no driver reinstallation is required.

This update is an actionable recovery and status correction, not proof that the physical controller fault or recurring driving pauses is eliminated. Original 100 ms source/host deadlines, 150 ms process watchdog, authentication/clock checks, explicit Resume and fresh contacts are preserved. No automatic process restart or automatic re-arm is introduced.
