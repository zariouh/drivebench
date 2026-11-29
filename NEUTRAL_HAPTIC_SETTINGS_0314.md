# Adjustable Adaptive 2D neutral haptics — Android 0.3.14

The user confirmed Android 0.3.13 vibrates with Interactive haptics both ON and OFF. That routing is the accepted baseline. This change adds local output preferences and keeps the existing touch/physical-detent/legacy-game category selection unchanged. Windows Receiver/Host/Core remain 0.3.10.

## User controls

The existing Your controls dialog now contains Neutral Haptic Feedback, Light/Medium/Strong choices, a 10–30 ms duration slider in 5 ms steps, and the existing local Test pedal vibration button/status. New-install defaults are enabled, Light, 15 ms. The previous pedal_vibration_enabled flag is retained, including an existing OFF selection.

On hardware reporting amplitude control, Light/Medium/Strong request native amplitudes 48/128/224 respectively. Light at 15 ms exactly retains the accepted 0.3.13 custom pulse. Without amplitude control, intensity choices are hidden and a device-default explanation is displayed; every saved intensity uses VibrationEffect.DEFAULT_AMPLITUDE. There is no misleading duration-based substitute for intensity. A saved preferred intensity is retained if capabilities temporarily become unavailable.

Duration adjustment uses Android's supported one-shot duration API whenever a usable motor is available. Android exposes no general minimum one-shot timing resolution query on the supported SDK range. Requested duration is not a guarantee of exact physical duration or a perceptible difference between adjacent steps. System scaling, motor characteristics and ROM behavior still govern actual feel. If no usable motor is reported, adjustment/preview widgets are disabled with an explanation.

Each changed selection applies immediately and saves through asynchronous SharedPreferences.apply() in the existing private controls preferences. Startup reads the same adapter/keys. Closing the dialog without Done does not discard haptic changes. Other control values retain their existing Done behavior. No controller restart, reconnect, pairing change or network call is needed to apply haptic choices. Opening settings retains the existing safe pause behavior.

## Preview and lifecycle

Enabling feedback, changing intensity or changing duration previews one selected pulse. Opening the dialog or initializing widgets does not preview; disabling feedback does not buzz. Rapid changes coalesce with a 60 ms settings-only debounce. That delay is never applied to actual pedal pulses. Removed callbacks validate identity before firing, so a cancelled callback cannot replay an old selection. Disable, dialog dismissal, background, surface loss and detachment cancel pending previews and existing queued work. The existing worker owns all capability checks, effect creation and vibrator service calls.

Output preferences are immutable snapshots. A change invalidates pending output and rebuilds its effect on the dedicated haptic worker. It does not reset the pedal contact or neutral-edge detector when only intensity/duration changes. Enable/disable retains the observer's existing reset behavior. Preview uses the same native backend and category policy as live neutral pulses. Request status remains a diagnostic, not a motor playback acknowledgement.

## Scope

- NeutralHapticSettings.kt: validated preferences, capability-aware pulse specifications and bounded settings-preview debounce.
- NeutralHapticPreferences.kt: immediate save and startup reload using existing private preferences.
- AndroidNeutralHaptics.kt: capability snapshot, configurable effect and immediate cancellation/update. The accepted send/category policy is unchanged.
- ControllerView.kt: preference application, capability/status bridge and preview lifecycle only. onTouchEvent remains byte-identical.
- MainActivity.kt/strings.xml: compact settings widgets using the existing panel/native controls/colors; saved at each selection. Actual inputPulse, onPause, onWindowFocusChanged and connection handling remain unchanged.
- Android version 0.3.14/code17; focused settings/preferences/preview tests.

AdaptivePedalMapper, ControlEngine, TouchInputDispatcher, NeutralCrossingHaptics, HapticPulseQueue, steering/gyro, networking, PC code, protocol and all safety thresholds remain byte-identical to 0.3.13. The existing neutral rearm/cooldown and automatic pulse stale/cancel rules remain unchanged. No new permissions, runtime libraries or build dependencies.

## Phone acceptance

Install over Preview and keep PC 0.3.10. In Settings verify the hardware explanation; try Light/Medium/Strong if offered and 10/15/20/25/30 ms. Each real selection should preview; opening/reopening should not. Switch OFF to silence both preview and neutral notches. Restart the app and verify selections survive. Repeat normal continuous-pedal crossings with Interactive haptics OFF and ON. A phone execution result must not be inferred from JVM tests or an API-return counter.

Android references: https://developer.android.com/reference/android/os/Vibrator#hasAmplitudeControl() and https://developer.android.com/reference/android/os/VibrationEffect#createOneShot(long,%20int).
