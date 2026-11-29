# Missed neutral notch after held throttle — Android 0.3.15

The user reports Android0.3.14 occasionally misses throttle-to-neutral feedback after holding throttle, then resumes feedback when returning from brake. Android0.3.13 routing previously worked with Interactive haptics ON and OFF. Preserve that native routing, the0.3.14 adjustable preferences, and all driving/network/safety behavior.

## Reproduced defect

NeutralCrossingHaptics previously cleared its remembered active side whenever both pedal outputs were zero before a geometric crossing. This loses the pending throttle-side cue during an uninterrupted contact. The mapper legitimately produces zero before the inward boundary if the thumb first returns downward to coast. Float arithmetic can also round throttle to zero a tiny distance before the exact geometric boundary, even while upward pressure remains held.

Both paths are reproduced using the actual Kotlin detector and unchanged AdaptivePedalMapper. With the0.3.14 detector,20focused Kotlin/JUnit cases produce6failures. With the correction, the same20cases pass. This proves the code defect and the correction; no timestamped haptic trace exists to prove which path caused the user's particular missed pulse. Holding time itself does not intentionally expire the detector's side memory.

## Correction

Remove only the premature zero-output disarm branch. Retain the last active side through pre-crossover coast/rounding, and consume it exactly once at the existing geometric boundary. The observer still resets on lift/cancel, new contact, mode/focus/stop/session eligibility loss, disable and calibration changes. Downward coasting outside the crossover remains silent. Starting in coast/neutral never creates an active-side history. Neutral hold/jitter cannot replay an already consumed cue.

The existing1dp spatial rearm,60ms haptic cooldown and40ms automatic pulse stale limit remain unchanged. A fresh queued pulse is aged from its crossing request, not the beginning of the throttle hold. No stale-worker deadline relaxation, repeated pulse, fake keepalive, smoothing, amplitude/routing/settings change or input-value modification is introduced.

## Focused checks

Eight additional tests cover long-held throttle with a diagonal coast path; actual Float zero immediately before the boundary; initial coast; jitter/held neutral after the crossing; lifecycle reset during coast; calibration extremes; independent steering-thumb lift with the same pedal pointer; and fresh versus stale worker requests after long idle. The previous coast test now explicitly requires silent downward coast followed by a pulse at the crossover, rather than codifying the premature disarm bug. Other existing test expectations are unchanged.

Only NeutralCrossingHaptics.kt, its tests, one new regression test file and Android version0.3.15/code18 change in app code. Mapper, ControlEngine, TouchInputDispatcher, ControllerView, AndroidNeutralHaptics, HapticPulseQueue, haptic preferences/UI, MainActivity, steering, gyro, calibration, phone transmission, PC0.3.10 and all safety thresholds are unchanged. Same Preview signer/package; existing settings and pairing persist on update.

## Supplied run evidence

The attached PC0.3.10 timing log records4suspensions and4completed recoveries, zero receive overflow, max receive queue26.235ms and max work7.152ms. Recovery intervals on PC monotonic timestamps are58.304/50.866/36.770/52.925ms. The later output-host-progress failure occurs with socket age8.392ms, receiver queue0 and both receive/admission threads alive. It remains an unresolved PC host failure; its exact cause is not identified or repaired here. The Android log's matching host-stop entry has UDP/valid ages8ms.

Neither supplied log records haptic edges or motor playback. They cannot correlate a missed notch with a specific recovery/host failure. WLAN completion events also do not establish radio airtime or a causal scan explanation. Preserve PC/network policy and investigate the separate host fault within its own scope. See verification/haptic-crossing-fix-0.3.15/device-run/ for the exact PC log and a clearly labeled Android excerpt.

## Phone acceptance

Update Preview in place; keep PC0.3.10 and existing haptic settings. Hold throttle, return through the crossover slowly and diagonally during the same thumb contact, then repeat brake-to-neutral-to-throttle. Expect one pulse at each active-side boundary entry, no repeat while stationary, and no lift/cancel pulse. Actual motor feel, scheduling and this user gesture still require phone acceptance; JVM/API success is not hardware playback acknowledgement.
