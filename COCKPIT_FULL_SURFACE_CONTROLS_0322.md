# Cockpit Full-Surface Optimization, stage 2

Android Preview 0.3.22 expands the existing Touch and Gyro control regions. Outer gutters are 6 dp per side and 2 dp at the bottom, plus safe insets. The header keeps a 48 dp action row and a 2 dp clearance before the controls. The center seam is 8 dp. The telemetry row has a 22 dp minimum and the warning row takes space only when a warning is visible. Short panels use compact guidance so the main graphics have room.

Gesture coordinates still come from Android pointer positions divided by display density. A region lookup only assigns a role to a new pointer. Steering and pedal travel, neutral crossover, response curves and throttle direction use the same dp displacement from the original contact. The same engine, dispatcher and haptics own active contacts. A held thumb keeps its role across the center seam and when a warning changes the panel height. Gyro pedal priority, neutral rearm and the steering indicator remain in the existing pipeline.

| Landscape viewport | Previous panel | Expanded panel |
| --- | ---: | ---: |
| 480 × 270 dp | about 192 × 130 dp | about 206 × 172 dp |
| 640 × 320 dp | about 272 × 180 dp | about 286 × 222 dp |
| 800 × 360 dp | about 352 × 220 dp | about 366 × 262 dp |

These are dimensions of each panel in a source-derived layout model with default text scale, no active warning, and matching combined insets of 48 dp horizontally and 24 dp vertically. Android insets and text metrics affect device dimensions. A two-line warning uses about 30 dp. The model also checks a 480 × 240 dp window with larger vertical insets. Actual visual rendering and physical thumb comfort still need an Android device.

The offline Gradle build passed, including 218 JVM tests in 26 suites. Added coverage verifies both edge regions and the seam, equivalent dp traces for Touch and Gyro, both throttle directions, full pedal output, haptic crossings and continuity of simultaneous touches after a resize. Lint matched the 15 baseline warnings. The signed Preview APK is compatible with PC 0.3.10 and has SHA-256 `f22f2716994aa933ca75af0f1e7e4fd7a2ff9d32750447935e419dec50ac8db2`. The source scope check covers 1021 protected files.

Evidence is in `verification/full-surface-controls-0.3.22/`.
