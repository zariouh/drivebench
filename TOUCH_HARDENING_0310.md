# Touch hardening — Android Preview 0.3.10

The user tested Android0.3.9 and reported being happy with the Adaptive 2D gesture. This revision applies the requested targeted multitouch/lifecycle audit. The findings below are code-review gaps, not claims that the user observed these faults.

Use Android Preview0.3.10/versionCode13 with the existing Windows Receiver/Host/Core0.3.10. Existing pairing/settings and the Preview signing identity are preserved. The tested Android0.3.9 source export and earlier0.3.8 restore point remain separate and unchanged.

## What was already correct

ControlEngine assigns a role on finger-down, stores it by Android pointer ID and retains the initial anchor. Steering and combined pedals are separate owners. Extra fingers cannot acquire occupied roles; moving across pad boundaries does not transfer ownership. UP removes its owner; CANCEL, Stop, mode changes and manual arm changes clear contacts. Recovery preserves the current gesture. Pedal values are finite, bounded and mutually exclusive. These engine, steering, GYRO and session behaviors are retained.

## Necessary corrections

| Finding | Correction |
| --- | --- |
| Existing POINTER_DOWN/POINTER_UP handlers ignored the other fingers' current event coordinates. | Consume all currently owned pointers by stable ID on fresh positional transitions, then acquire/release only the changed pointer. This avoids leaving the other thumb at an earlier position until a later MOVE. |
| A new ACTION_DOWN could leave orphaned ownership after a missing terminal event. Final UP removed only its reported ID. | Treat DOWN as a new stream boundary; final UP ends the whole stream. Normal additional thumbs use POINTER_DOWN and never clear other owners. |
| The zero-width crossover could alternate tiny throttle/brake values under thumb jitter. | Add a spatial neutral band of ±2dp around the existing crossover. Both pedals are exactly zero throughout that band. No temporal smoothing, hysteresis latch, dwell, recentering or output hold is added. |
| Android-specific routing had no direct JVM event-sequence coverage. | Extract the existing routing into a small Android-independent TouchInputDispatcher, called by ControllerView using the real MotionEvent action/index/IDs and dp coordinates. Test this same production dispatcher. |

At default crossover35dp, throttle fades from8to33dp inward; both pedals are zero from33through37dp; brake starts beyond37dp and still reaches full at120dp. The 5dp upward deadzone, full travel, curve settings and initial anchor remain. A fast jump can cross the entire band in one event and immediately produce the current target pedal; there is no mandatory neutral output frame. Small excursions within ±2dp cannot alternate the two pedals; larger deliberate movement still switches normally.

## Event contract

- DOWN clears orphaned contacts even if the new position is rejected as stale; a stale position cannot acquire a role.
- POINTER_DOWN updates existing owners from that event and admits the new ID only if its starting pad's role is free. Ignored extra fingers never inherit roles later through MOVE.
- MOVE resolves each owned ID afresh from the complete event, independent of pointer-array order; missing/invalid positions release only their owner.
- POINTER_UP always releases the changed ID. Fresh surviving positions are consumed; stale surviving positions are ignored. Other thumbs retain their IDs/anchors.
- UP always removes the final ID and purges any orphaned contacts; CANCEL/OUTSIDE always clear input and retain the existing cancellation/Stop callbacks. Parent interception is released at stream end.
- Latest positions are used directly; intermediate historical MOVE samples are unnecessary for this stateless geometry. Render sampling cannot advance or latch input state.

The existing 50ms delayed-position guard and its callback remain. POINTER_UP positions use that same guard when updating survivors, while the release itself is unconditional. All existing connection thresholds, source timestamps/publication machinery and Stop/recovery policy remain unchanged.

## Scope and validation

Production changes are limited to ControllerView.kt, the new TouchInputDispatcher.kt, the spatial band in AdaptivePedalMapper.kt and the Android version. MainActivity settings, ControlEngine, InputPublication, networking, receiver code, protocols, steering/GYRO math and connection safety thresholds are byte-identical to0.3.9.

See TOUCH_HARDENING_0310_BUILD_VERIFICATION.md and verification/touch-hardening-0.3.10/ for actual checks, reference provenance, scope hashes and diff. The updated reference generator calls the unmodified Lab B math separately with the throttle edge at crossover−2dp and brake edge at crossover+2dp. The old0.3.9 Lab evidence remains historical and unmodified.

Physical acceptance of this revision is pending: install the APK over Preview, retain PC0.3.10, try either thumb first, repeatedly lift/reapply each thumb while holding the other, cross pad boundaries, sweep rapidly between pedals, then check gentle movement around neutral and Stop. No new network diagnosis or Wi-Fi policy change belongs to this revision.
