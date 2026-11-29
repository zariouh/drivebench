# Adaptive 2D Throttle Direction — Android0.3.16

The existing touch algorithm measures inward distance as originX-currentX and upward distance as originY-currentY, both in dp. A DOWN event fixes the anchor. Only the vertical distance feeds throttle pressure; inward distance controls the smooth throttle fade, neutral crossover and brake curve. The touch pad accepts an anchor anywhere in its right region and keeps ownership by Android pointer ID throughout the gesture.

## Mapping

ThrottleDirection.UP passes the upward distance unchanged. DOWN reflects that distance before the existing zero clamp,5dp vertical dead zone, calibrated travel and exponent are applied. This is a coordinate reflection, not1-output or a negated analog value. Initial contact remains zero. The complete existing fade/brake/crossover algorithm is reused, with an optional direction argument defaulting toUP. Braking does not read the direction or vertical pressure. Gyro retains its original algorithm.

The fixed origin, lateral neutral band, gesture region and calibration do not need adjustment: a downward gesture starts higher on the same right pad, leaving the selected70–170dp travel below it. Upward mode retains its existing guidance. Downward mode shows a down arrow and higher-start guidance; the settings hint explains both. No forced anchor shift, region lock, sensitivity rescale, output latch, temporal filter or change to neutral geometry is introduced. Actual usable travel on a particular landscape screen still needs a phone check.

## Setting, persistence and safe application

The existing Your controls dialog has a compact native RadioGroup under Adaptive2D with the exact options Slide Up to Accelerate and Slide Down to Accelerate. Missing or invalid stored values default toUP, preserving all existing users. ThrottleDirectionPreferences saves the enum name under adaptive_throttle_direction in the existing private controls SharedPreferences using asynchronous apply(), independently of Done; startup loads the same adapter/key. Other calibration, haptic and pairing keys are untouched.

Changing the value synchronously removes only the active Role.PEDALS contact in ControlEngine, preserving steering and gyro contacts. TouchInputDispatcher already admits roles only on real DOWN/POINTER_DOWN events, so a MOVE from the still-held old pointer cannot reacquire pedals. A new thumb contact gets its own current-position origin; lifting the retired ID cannot release that new contact. Selecting the already active value does nothing to a live gesture.

ControllerView cancels pending haptics before an actual change and publishes the new detached render snapshot/description immediately. This prevents a stale notch or an abrupt reversal of a held pedal. Normal throttle/brake switching never changes this setting or resets a gesture. The selector does not send network messages or reconnect; opening the settings dialog retains its existing safe Stop/pause behavior.

## Changed components

- ThrottleDirection.kt: small enum, vertical coordinate transform and defensive stored-value decoding.
- AdaptivePedalMapper.kt: optional direction argument and one transformed vertical-distance expression; remaining calculation text unchanged.
- ControlEngine.kt: local preference with targeted pedal release, and direction passed to the mapper.
- ThrottleDirectionPreferences.kt: one-key startup/save adapter following the existing haptic preference architecture.
- MainActivity.kt/strings.xml: selector, immediate save/startup restore and accurate guidance/accessibility strings.
- ControllerView.kt/InputPublication.kt: safe UI application and direction carried in the immutable graphics snapshot for the arrow. MotionEvent handling and input-time publication guards are unchanged.
- Android version0.3.16/code19 and two focused test files.

TouchInputDispatcher, NeutralCrossingHaptics (including the0.3.15 held-throttle correction), native haptic backend/queue/preferences, PhoneLink, wire formats, PC Receiver/Host/Core0.3.10, safety thresholds and all connection behavior are unchanged. No dependencies or permissions added.

## Verification coverage

Focused actual Kotlin/JVM tests include all756 independent Lab reference vectors mirrored for Down, the existing756Up vectors, both monotonic throttle directions, brake/neutral independence, exclusive bounded analog outputs, wrong/invalid directions,100uninterrupted switching cycles per mode, current-pressure return from brake, safe live preference changes, ignored held-pointer moves, fresh-pointer ownership and old-pointer release, UP/CANCEL release, steering independence, both-direction repeated neutral notches and long-hold/coast behavior, queued-notch cancellation, gyro compatibility and detached render state. A200dp model demonstrates full70/120/170dp throttle travel from appropriate start points in both directions.

Preference tests use the actual production adapter against a SharedPreferences contract fake, checking immediate apply and reload through fresh connections, safe defaults and preservation of other preferences. They do not execute Android's disk implementation or a physical process restart. Full build/lint/test/signature/scope results are in THROTTLE_DIRECTION_0316_BUILD_VERIFICATION.md.

Phone acceptance: update Preview in place, keep PC0.3.10, check both selector choices and restart persistence, try full travel from a comfortable upper/lower anchor, repeat uninterrupted throttle-brake-throttle transitions and neutral notches, and verify fresh-touch behavior after changing direction. Native motor feel, gesture comfort and OS window/input lifecycle execution remain physical-device checks.
