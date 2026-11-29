# DriveBench Cockpit Full-Surface final verification

Android Preview 0.3.23 (code 26) with PC receiver 0.3.10. Audited 0.3.21 as the pre-expansion baseline and 0.3.22 as the original expanded cockpit.

## Confirmed fix

During an inset change, 0.3.22 moved the panel 12 dp relative to two stationary fingers. The resulting frame changed steer from 39.5% to 23.7%, released 3.6% throttle, and applied 6.0% brake. In 0.3.23, the same replay keeps all three outputs identical. `ControllerView.kt` reports the panel-origin movement. `ControlEngine.kt` translates each held contact and its origin together, preserving the pointer ID, role, and displacement. `DrivingSurfaceBoundsTest.kt` covers this movement, including neutral haptics. The Android preview version was bumped in `android/app/build.gradle.kts`.

## Panel measurements

Dimensions in dp per panel. Both steering modes measured the same. Android 15 at xxhdpi, default font scale, simulated 28 dp left cutout and side and bottom gesture insets. Android 14 at mdpi matched the final dimensions, with pre-expansion heights rounded to the lower integer.

| Landscape viewport | 0.3.21 | 0.3.23 |
|---|---:|---:|
| 480 × 240 | 194 × 99.7 | 204 × 142 |
| 480 × 270 | 194 × 129.7 | 204 × 172 |
| 640 × 320 | 274 × 179.7 | 284 × 222 |
| 800 × 360 | 354 × 219.7 | 364 × 262 |

## Checks

- All 219 Android unit tests passed across 26 suites. Lint reported zero errors and the same 15 warnings as 0.3.22. Debug assembly and APK signature verification passed using the existing preview certificate.
- All five headless Android view and MotionEvent tests passed. Both modes fit the tested viewports without scrolling or panel overlap. The checks covered the compact header, title and duplicate instructions, 48 dp minimum action targets, Settings mode selection, Connect pairing choices, and maximum telemetry values. The paired feedback-lag state was injected.
- Gyro checks covered the semibold calibration prompt above the controls, keeping the prompt when a rotation sample is missing, briefly confirming a successful recenter, retaining the Center button, and drawing the steering marker at its expected position with a synthetic rotation sample.
- Two-pointer event dispatch verified independent steering and continuous throttle → neutral → brake → throttle at 100% pedal travel in both throttle directions. Ownership survived a resize, and a drag ending over Settings left it closed. Unit replays covered same-dp analog response, new panel edges and the inactive seam, cancellation, gyro brake priority, and neutral haptic crossing.
- Offline Practice, Pause/Resume, neutralization and automatic recovery were covered by state and protocol tests. Source comparison confirmed the existing PC receiver, pairing, transport, and safety code are identical to 0.3.22.

## Device checks remaining

Physical thumb reach and comfort, OEM navigation and cutout handling, real sensor and haptic behavior, and live PC pairing, Pause/Resume and Wi-Fi interruption recovery still require an Android handset and PC receiver. Large font scales were outside this run.
