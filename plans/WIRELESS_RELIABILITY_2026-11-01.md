# DriveBench wireless reliability plan — 1 November 2026

Status: original researched proposal. Work packages A and B were approved and implemented in record31; read WIRELESS_RECOVERY_037.md for the final coordinated candidate and the latest first-qualifying-packet recovery policy. The historical proposal below is preserved for design rationale. Installed baseline remains Android Preview0.3.4/code7 and Receiver0.3.6. The user explicitly rejects requiring Ethernet or other extra hardware for the wireless product. No new hardware test or generic capture loop is requested by this plan.

## 1. Diagnosis from the full evidence

The problem is a combination of real transient delays and a software policy that turns each short freshness failure into a latched stop requiring manual Resume. A normal application cannot guarantee that every Wi-Fi path, vendor firmware, OS scheduler and UI frame always stays below our thresholds. Continuing to tune only the PC receive worker cannot solve this combination.

| Evidence | What it establishes | What it does not establish |
|---|---|---|
| PC driver/LFS works and phone has driven the car | End-to-end output exists | Reliability |
| Connection/pairing later succeeded | The old routing and binding failures are no longer the explanation for these driving pauses | All future network issues resolved |
| Receiver0.3.5 clock-interval correction; pauses continued | A reproducible clock-model issue was fixed, with original conservative deadlines | Clock changes alone fix physical pauses |
| Both PC/phone hotspot arrangements tried; Windows power-plan test reported no fix; Android lock held | Repeating those generic steps is not a good next implementation strategy | Every radio/power feature is active, or all configurations are equivalent |
| Earlier captures show roughly17ms phone timestamp intervals arriving as131–168ms gaps/bursts | Delayed/bunched delivery exists before the relevant NIC observation point | Which radio, AP or driver buffered it; actual over-air time |
| Receiver0.3.6 same-run packet1928/4100 NIC-to-read return~0.243/0.242ms | These matched faults have no100ms C# unread-socket delay after that NIC point | All older stalls had the same cause, or no other PC stall is possible |
| Phone UI ages20.652→37.811→55.147ms, packet462Stop in pilot capture | A genuine phone control-publication stall caused one pause | Its exact rendering/GC/scheduling trigger |
| Current source100ms, packet40ms, UI/sensor50ms, feedback150ms and manual re-arm after expiry | A brief delay can produce a persistent interruption by design | That each number is an independently validated universal product requirement |

Important: accepted-packet age, source age and socket silence differ. A packet may arrive but be too old to accept. Drop Epoch can follow expiry and the diagnostic retains earlier rejection labels. Recent feedback is not proof of fresh input. Post-pause WINDOW_FOCUS observations and cumulative post-event maxima cannot be retroactively assigned as causes.

## 2. The feasibility constraint we must acknowledge

If no new usable control data arrives for150ms, a100ms stale-output cutoff necessarily produces an interruption in active output. Thread priority cannot create the missing samples. It is impossible to promise both indefinitely uninterrupted active input across such a gap and never using a sample beyond100ms without changing the policy or predicting/holding older input.

Recommended first objective: retain the existing100ms software neutralization deadline, reduce delay sources, and eliminate unnecessary MANUAL Resume after a short recoverable interruption. This can leave a brief neutral dip; it does not promise hard real-time or zero radio latency. Smoother behavior across gaps longer than100ms would require a separately disclosed bounded-hold/deadline tradeoff. Do not silently implement that tradeoff here.

## 3. Work package A — separate transient suspension from an intentional stop

Introduce three logical states:

- DRIVING: only validated current full-state samples may drive the output under the original source deadlines.
- TEMPORARILY_SUSPENDED: expired/stale input is neutralized at the existing deadline; the connection and the user's original drive intent may remain eligible for one bounded recovery attempt. No active output is kept alive by a timer, neutral packet, health response or receipt timestamp.
- STOPPED: explicit Stop, app background/focus loss, touch cancellation, session/trust change, driver failure, clock-confidence failure or recovery-window exhaustion cancels eligibility and requires deliberate Resume.

This is a deliberate proposed revision of the earlier rule that every source/UI/feedback expiry must latch until manual Resume. It does NOT weaken the stale-output cutoff. Existing behavior must remain unchanged until this policy change is accepted and implemented as a coordinated protocol/state-machine update.

Recovery conditions must all hold:

1. The original explicit drive-intent identifier remains current; no Stop/cancel/background/mode-change or hard fault occurred since it was granted.
2. The attempt is inside a bounded window measured from the FIRST interruption. Test300ms as an initial prototype candidate alongside250/500ms; select the smallest adequate value from trace tests. This is a proposed recovery window while OUTPUT IS NEUTRAL, not permission to hold old throttle for that duration. Repeated packets, neutral frames or status traffic cannot extend this window indefinitely.
3. The PC output Host has acknowledged a new neutral epoch. An expired Host epoch is never revived or relabelled. Existing independent Host deadline enforcement stays enabled.
4. A one-time authenticated challenge/generation exchange requires a newly produced authoritative phone snapshot after the recovery request and current UI/input-dispatch progress. The networking thread cannot simply add a fresh timestamp or generation to a cached snapshot.
5. At least two new snapshots from distinct real control-production cycles after the challenge pass the existing source/packet/UI/sensor/clock/authentication/sequence checks at actual processing time, with current live touch contacts or actual gyro samples. Duplicate packets do not count as two updates. A newer snapshot is required if the handshake itself consumes the age budget.
6. Any explicit Stop or loss of focus wins races against pending grants, neutral acknowledgments, late packets and recovery completion. Cancelled intent identifiers are never reusable.

If any condition fails, stay neutral; when the window expires, enter STOPPED and show a clear reason. Add recovery hysteresis: a momentary grant must not restart the recovery window indefinitely. Test a500ms healthy-input period before treating a later interruption as a separate episode; this is a provisional stability parameter, not a longer source lease. Sustained instability stays neutral and eventually latches. A stationary held finger can be continued only when the genuine input owner has processed current event/lifecycle state and validated that contact, not because a network thread still remembers its last coordinate. Finger-up during the gap must produce neutral/current controls on recovery, not resurrect prior throttle.

This state transition must be designed across Phone SessionCoordinator, receiver Admission/control protocol and HostConnection coordination. Host InputLease's expired-epoch latch can remain: recovery uses a new neutral epoch plus new fresh active input, never an expired frame. Version/feature negotiation must prevent mismatched old/new applications from entering the new recovery mode; old peers retain strict behavior or are clearly rejected. Deliver one coordinated Android/Windows candidate, with a rollback baseline.

## 4. Work package B — remove the avoidable Android rendering dependency

Current MainActivity publishes PhoneSnapshot from a Choreographer frame callback and also updates gyro/control state, invalidates the pad and refreshes labels there. The sender can wake on time while this producer is55ms stale. Android documentation explicitly says that Choreographer callback timeliness is not guaranteed; its NDK guidance separates input/sensor handling from rendering callbacks.

Implementation direction:

- Give the control engine one clear state owner. Route timestamped touch events, lifecycle/Stop events and actual sensor samples into it through bounded ordered handoffs.
- Publish immutable control snapshots independently of successful screen drawing/VSYNC. Rendering reads a render snapshot; it does not supply the networking freshness clock.
- Keep genuine main/input-dispatch progress and source/sensor timestamps as independent freshness inputs. If actual input dispatch stops, active output must still expire. A background sampling loop that merely restamps cached controls is expressly forbidden.
- Touch event timestamps require explicit conversion/validation against the existing monotonic timebase; never treat a delayed old MotionEvent as newly sampled just because it was dispatched now. Preserve timestamp semantics for stationary held contacts, lifecycle state and gyro sampling separately.
- Make the UI thread cheap: no socket work, log/report construction, avoidable formatting/allocation, settings I/O or blocking locks in the input path. Update numeric readouts only when changed at a modest rate. Reuse drawing objects; render on changes or a separately paced render thread if needed.
- Move rendering to SurfaceView/dedicated drawing only if the small existing View cannot meet the measured budget; do not require an unnecessary wholesale native/game-engine rewrite.

Use an Android system trace/frame timing during development to distinguish rendering/layout, UI locks, scheduler stalls and GC. That is developer validation built into the candidate workflow, not another prerequisite hardware exercise for the user.

## 5. Work package C — handle bursts and feedback without fake freshness

Keep full-state, sequenced UDP and its fixed memory bounds. Authenticate and classify a received burst, honor every authenticated Stop/cancel transition, then prefer the newest eligible full-state DATA sample. Do not replay obsolete steering/throttle states one-by-one or retransmit old inputs to manufacture continuity. A latest-state policy must not discard a Stop hidden by a later raw unauthenticated datagram; Stop/generation handling is explicit and authentication precedes state coalescing.

Separate connection/feedback health from source freshness:

- Return bounded event-driven feedback to real authenticated incoming input, including an explanation when the data is rejected as stale. Existing feedback is emitted only for accepted input, which can make feedback disappear exactly when the input-age gate is rejecting a delayed burst.
- Such feedback reports last accepted/applied sequence, source age and state; it never renews active input, resets the source deadline or grants an expired epoch. A live connection carrying old data remains neutral.
- No new periodic network heartbeat, synthetic control packets, busy traffic, blanket retransmission or send-rate increase. Feedback remains paced and bounded, driven by actual input/events. Preserve congestion discipline and bounded queues.
- Avoid adding a conventional multi-frame jitter buffer to this controller by default: it intentionally adds latency and cannot create missing present-time input. Networked-physics interpolation techniques are not automatically suitable for an external gamepad input stream.

The soft-suspension policy should apply coherently to feedback delay as well as source/UI jitter. A short return-path interruption must not create a second independent permanent Stop after the PC already entered a recoverable neutral state. Explicit or prolonged failure still stops.

## 6. Work package D — reduce radio jitter using supported controls, without depending on them

Retain the already implemented foreground-connected WIFI_MODE_FULL_LOW_LATENCY request and its release on background/disconnect/destruction. Do not advertise acquiring the same lock again as a new fix. Validate the actual lifecycle and effective behavior where development tools expose it; report request-held versus effect-verified separately. Android implementation depends on vendor HAL/driver and platform conditions. A regular app cannot force every user's firmware or AP into deterministic low latency.

Review packet pacing, allocation and socket usage so the app does not create its own bursts. Keep the existing small, evenly paced full-state stream. Any future QoS/traffic-class experiment must be a capability-checked, reversible measured optimization, not assumed effective or necessary for normal use. No root/ADB force commands, Ethernet, USB, new router or adapter tuning as product requirements. Generic hardware/settings changes are not the next development plan.

## 7. Build and validation order

1. Extract the new suspension/recovery policy into deterministic testable state machines first. Specify Stop precedence, intent cancellation, nonce/epoch rules, Host neutral acknowledgment and recovery-window start/exhaustion before touching transport callbacks.
2. Replay timing from ALL retained captures against reconstructed, explicitly documented clock-bound scenarios. Captured payloads are re-signed with test keys only inside the offline harness; this is not independent HMAC verification of user traffic. Some captures lack sync records, so replay is timing/adversarial validation, not an assertion of exact original clock/admission state.
3. Test the actual sender/receiver/Host bridge with generated packet timing and blocked render/UI/input/network workers. Distinguish a slow renderer (control producer should remain healthy) from a stopped input owner (must neutralize). Inject40–200ms delivery bursts, 55–100ms real UI stalls, old/reordered/duplicate packets, queue overflow and missing feedback. Test long outages separately.
4. Fuzz every Stop/background/touch-up/session/mode-change/driver-fault boundary against pending recovery grants and Host acknowledgments. Once Stop/cancellation is observed by the relevant state owner, no cancelled intent or expired epoch may restore active output. In-flight input before a remotely unobserved Stop is still subject to the unchanged source deadline; this distributed system cannot promise zero propagation delay for Stop. No repeated neutral/health traffic may renew a stale active sample or keep recovery eligibility alive.
5. Measure normal control latency and allocations. Recovery must not improve pause counts by permanently buffering controls or moving latency into hidden queues. Keep explicit counters for brief neutral suspensions, manual stops and recovery completion/failure; do not simply remove visible pause messages.
6. Ship a matched Android/Windows candidate, tested against the unchanged independent100ms Host lease. One ordinary Wi-Fi driving comparison on the existing equipment is the user acceptance run, with bounded automatic diagnostic export. No more capture-tool releases or hardware questionnaires as prerequisites.

## 8. Definition of done and honest limits

- Recoverable short-jitter traces no longer require repeated manual Resume; recovery always uses a new validated snapshot/neutral epoch and current drive intent.
- Stale output still neutralizes under the original software100ms source deadline. No frozen positive throttle, cached-frame timestamp refresh, health-only renewal or old-generation revival.
- Intentional Stop/background/cancel/driver/session/clock failures remain latched and need Resume; extended silence stays neutral and eventually latches.
- Renderer stalls do not alone block fresh control production; a real input-owner stall remains detectable and safe.
- Baseline low latency and fixed memory bounds remain; no extra hardware, root, network heartbeat or gratuitous traffic.
- Target a10-minute ordinary-Wi-Fi run without involuntary MANUAL pauses under recoverable jitter, then longer/multiple-device qualification. This is an acceptance target, not a guarantee for arbitrary outages.

A strict100ms cutoff with a150ms absence of usable input must still produce some neutral time. Eliminating even that neutral dip requires an explicitly approved bounded-hold/latency-policy change. It must not be hidden inside this recovery design. Severe interference or unsupported firmware cannot be fixed by pretending fresh input exists.

## 9. Research used and boundaries

Primary references checked1November2026:

- Android game loops: https://developer.android.com/games/develop/gameloops — callback timeliness, UI-thread work and separation of logic/rendering. Supports the Android architecture review, not a claim that drawing alone caused the recorded stall.
- Android NDK Choreographer: https://developer.android.com/ndk/reference/group/choreographer — input/sensor handling separately from render callbacks. The current app is Kotlin/View; this is architectural guidance, not a requirement to migrate to NDK.
- AOSP Wi-Fi low latency: https://source.android.com/docs/core/connect/wifi-low-latency — vendor HAL/driver support and activation conditions. This does not establish actual activation on this crDroid build; do not make internet access a new product requirement from a broad platform-doc condition without source/device validation.
- WifiLock API: https://developer.android.com/reference/android/net/wifi/WifiManager.WifiLock — isHeld reports acquisition, not a measured latency guarantee.
- IETF RFC8085: https://www.rfc-editor.org/rfc/rfc8085.html — UDP applications must cope with delay, loss, duplication/reordering and aggregate traffic/congestion. It does not prescribe our recovery thresholds or state machine.

Glenn Fiedler's original state-synchronization discussion was reviewed as supporting networking context: https://www.gafferongames.com/post/state_synchronization/ . Its deliberate multi-frame jitter buffer is for synchronized game state, not a plug-in fix for this low-latency external controller. The proposed soft recovery/intent handshake is our design recommendation, not an Android or IETF mandate.
