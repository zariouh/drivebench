# Cockpit First Control Center

DriveBench Android Preview 0.3.20 opens a touch-modal side panel from the 48 × 48 dp gear. The panel uses a near-black surface, a brief slide, a fixed Close action and scrollable tabs. Android Back closes the panel. Opening it releases active contacts and stops driving through the existing safety action. A connected session stays available for manual Resume after closing.

| Section | Existing features it contains |
| --- | --- |
| Controls | Touch and Gyro selection, steering travel, gyro full-turn angle, inversion and the existing Center action |
| Pedals | Adaptive 2D travel, response and crossover, throttle direction, shared gyro pedal travel and neutral haptic adjustments and testing |
| Connection | Live connection state, remembered-PC reconnect, QR and paste pairing, details, cancellation and safe Disconnect |
| Advanced & Diagnostics | Existing input timing, touch resets, pause history and connection logs, plus About and version |

The shared travel slider follows the selected driving mode. Haptics and throttle direction retain their immediate-save behavior. Close and Android Back both save the other edits and reset gyro calibration as Done previously did. The Center action closes the panel and invokes the existing calibration action. Opening the panel does not start another activity. Pairing actions still launch their established workflows.

The offline Gradle build, 210 tests across 24 suites and lint passed. Lint matched all 15 baseline warnings and reported zero errors. The APK kept the existing Preview certificate and PC 0.3.10 compatibility. Its SHA-256 is `cec3bb566131253f3906fa2e6189f57e4eedda6cf4344b69ae14d4f9cab906e0`. Source checks cover 943 protected files, the preference keys and bounds, and the controller and connection implementation. The layout was checked with a compact landscape model. No Android device or emulator was attached to verify the animation, focus, or physical gestures.

Evidence is in `verification/control-center-0.3.20/`.
