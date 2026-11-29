# Cockpit First, stage 1

Android Preview 0.3.18 puts the existing steering and pedal surfaces between a compact header and a compact percentage row. The header stacks DriveBench and connection status, with Connect or Connection, the Settings gear and contextual Center and Stop or Resume. The header actions have 48 dp touch height. The Settings target is 48 × 48 dp. The bottom row shows steering, throttle and brake in three equal-width cells. The status hint has room for two lines so wrapping does not change the driving surface height.

Touch and Gyro selection are at the top of Your controls. The existing mode-switch actions and button styling apply there. Adaptive 2D controls in the dialog follow the selected mode. The app version appears at the bottom of Settings. The driving screen itself does not scroll.

## Scope and verification

MainActivity changes the layout and presentation. The existing controller view receives the larger space with its original hit testing and drawing code. The Settings gear uses a vector drawable and accessible label. The Preview version is 0.3.18, code 21, for PC 0.3.10.

The offline Gradle test, lint and debug assembly passed in 39.7 seconds. All 205 unit tests passed in 23 suites. Lint reported zero errors and the same 15 warnings. Source comparison verified 874 protected baseline files and the existing input scheduling, center, Stop, connection, haptic and lifecycle code inside MainActivity. The signed APK passed package, version, archive and DEX checks. Its SHA-256 is `6e9a59b3e7089b66a160b7cdf02758ac2ba1a258bdc3ead96c259ad5aa7a7d7e`.

A layout budget check covered 480 × 270, 568 × 320 and 640 × 360 dp using representative insets, with all contextual actions present. The check models the layout at normal text size. A phone is needed to verify actual rendering, reach and fit with device font scaling and cutouts. No Android device was attached.

Evidence is in `verification/cockpit-first-0.3.18/`.
