# Neutral notch — Android Preview 0.3.11

Use Android Preview0.3.11/versionCode14 with the existing Windows Receiver/Host/Core0.3.10. This feature is entirely local to the Android controller. No new settings screen, pairing change, network message or connection threshold is introduced.

## Feedback behavior

- Throttle into the neutral crossover: one short pulse.
- Neutral into brake: no pulse.
- Brake into neutral: one short pulse.
- Neutral into throttle: no pulse.

This repeats during the same held contact. Holding any position produces no repeat. A fast event that traverses the whole neutral band counts as a single crossing even if no sample lands inside it. Returning downward to coast away from the crossover does not generate a notch. Ordinary lift, CANCEL and OUTSIDE are silent; the pre-existing finger-down feedback remains unchanged.

The existing pedal neutral band is33–37dp at the default35dp crossover. The haptic observer reads that same band; it never changes the band or pedal values. After a pulse it requires an actually active pedal at least1dp beyond the band edge to rearm. A60ms haptic cooldown consumes excessively rapid crossings without delaying them or playing them later. Normal repeated crossings remain available. The cooldown is retained across contact resets so a quick lift/reapply cannot bypass it.

## Local hardware output

Requested effect: a15ms one-shot, amplitude48/255 where amplitude control exists; otherwise Android's default amplitude. Actual strength, waveform and duration depend on actuator, firmware and system touch intensity. System Touch feedback disabled means the effect is suppressed. The view's own haptic-enabled/focus/visibility flags are also respected.

VibratorManager is used on API31+, the legacy Vibrator service on API26–30. API33+ receives touch VibrationAttributes; earlier APIs use sonification AudioAttributes. VIBRATE is a normal manifest permission, with no runtime dialog. No motor, unavailable service or runtime vibration error degrades to silence.

A dedicated DriveBenchHaptics worker owns all motor discovery, capability/settings queries and vibration/cancel service calls. Gesture processing only updates a small read-only observer and posts a bounded request. One pending request is coalesced; requests older than40ms are discarded. Generation tokens invalidate pending feedback on lift, cancellation, Stop, focus/background, surface loss, detach and contact replacement. Token freshness is checked again after the settings query. An already issued short pulse may be cut short by cancellation; no cancellation path creates a pulse. There is no sleep, join or hardware call in crossing detection, control publication or rendering.

## Components

| Component | Responsibility |
| --- | --- |
| NeutralCrossingHaptics / NeutralPedalHaptics | Read-only edge detection, haptic-only rearm/cooldown, contact identity and silent lifecycle reset. |
| HapticPulseQueue | Bounded asynchronous handoff, coalescing, age/generation checks, quiet failure. |
| AndroidNeutralHaptics | Worker-owned Android vibration APIs and system preferences. |
| ControllerView | Observe only fresh touch positions after normal control calculation; reset on lifecycle boundaries. |
| MainActivity | Haptic-only cancellation at Center, Settings, connection menu and background; existing controls/network behavior unchanged. |

ControlEngine, TouchInputDispatcher, steering/gyro, calibration, source publication, networking, PC code and thresholds remain unchanged. AdaptivePedalMapper only exposes its existing2dp band constant internally; calculation text and values are unchanged. The756 existing reference cases and all prior tests remain applicable.

## Verification

See NEUTRAL_HAPTICS_0311_BUILD_VERIFICATION.md and verification/neutral-haptics-0.3.11/ for the completed results, scope diff/hashes, test XML and APK verification. Device motor feel remains a physical check: keep one thumb down and perform throttle → neutral → brake → neutral → throttle repeatedly, then hold neutral, make small edge movements and lift. The user-selected15ms starting point may need later tuning for the Realme/crDroid actuator; no adjustment UI is added in this step.

## Android development cache

The existing SDK35/build-tools35.0.0, JDK17.0.17, Gradle8.11.1, Gradle dependency/transformation caches and official-Maven download cache are reused. The active workspace's build-tools/drivebench-android-cache.json records their locations. The build is attempted with --offline first; this revision requires no dependency or tool download. Preserve this cache and consult the manifest before any future setup. Runtime retention is best effort; source checkpoints and signing material remain separate from tool caches. Do not bundle SDKs, Gradle caches or the private Preview key into source exports.

## API references

- https://developer.android.com/develop/ui/views/haptics/haptics-apis
- https://developer.android.com/reference/android/os/Vibrator
- https://developer.android.com/reference/android/os/VibrationAttributes
