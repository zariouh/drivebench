# Cockpit Full-Surface Optimization, stage 1

Android Preview 0.3.21 removes the main-screen title. Connection status sits left, the Connect action is on the right when offline, and Center, Stop or Resume and the gear remain contextual. The header is 48 dp tall, and each action has at least a 48 dp touch target. App name and version are in Control Center → Advanced & Diagnostics → About.

The top strip reads the existing gyro calibration flag. It shows the semibold Hold naturally · Tap CENTER cue when a supported gyro needs centering. A successful Center action shows Gyro centered for 1.5 seconds. The pre-calibration cue was removed from the drawing canvas.

Routine practice and driving messages no longer occupy the footer. Setup progress, link errors, recovery, pauses, motion sensor and throttle safety guidance still surface. The telemetry row uses the former message area whenever there is no warning, keeping the previous control-panel height budget. All three telemetry values keep their existing calculations and labels.

The offline Gradle build, 214 tests across 25 suites and lint passed. Lint matched the 15 baseline warnings. The APK kept the Preview certificate and PC 0.3.10 compatibility. Its SHA-256 is `dfa0e988a141be43566da1665bdb58d8f2b6c31c66cd2193c61994db8045ed60`. Source checks cover 983 protected files, and the layout model checks default font scale in compact landscape down to 480 dp. No native device was attached for visual or accessibility interaction tests.

Evidence is in `verification/full-surface-header-0.3.21/`.
