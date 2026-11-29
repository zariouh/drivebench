# DriveBench 0.3.10: two hotspot configurations

4 November 2026, Africa/Casablanca. Applications: Android Preview 0.3.8 and Receiver/Host/Core 0.3.10; source hold 200 ms. This is a physical-run assessment. No application code, build, deadline, admission policy or Wi-Fi setting is changed by this record.

## Main result

The user reports smooth, Monect-like gameplay with both devices connected to a second phone's hotspot. The PC-hosted Mobile Hotspot still produces repeated releases, but controls now resume at the user's current thumb position rather than requiring a new finger press. This is evidence of improved touch continuity and a working configuration, while the PC-hosted hotspot experience remains unacceptable.

| Observation | PC hosts the hotspot | Second phone hosts the hotspot |
| --- | --- | --- |
| User experience | Repeated releases; returns to current thumb position | Smooth gameplay; no noticed interruptions |
| PC lifetime suspensions / recoveries | 86 / 86 | 4 / 4 |
| Complete pairs available in bounded PC history | 15, plus an initial unmatched recovery | All 4 reported recoveries |
| Recorded Recovering-state interval | 173.467–298.191 ms; median 267.010 ms | 44.733–66.137 ms; median 58.285 ms |
| Recorded contact-clear history in Android report | Empty | Empty |
| Receive ring overflow | 0 | 0 |
| Lifetime maximum admission queue age | 33.899 ms | 39.187 ms |
| Windows media-streaming request | Unavailable: no unique connected WLAN mapping for hotspot IP | Request error 0; prior False; effective True |

Recovery intervals are measured between PC Recovering and Automatically recovered log records. They measure application admission-state transitions, not directly instrumented game/ViGEm output duration or raw radio outages. The first history retains only its last 32 transitions; its 15 measured pairs cannot describe all 86 events. Run durations differ, so the raw counts are not a controlled percentage improvement or a packet-loss rate.

Several first-run expiries occur about 172–185 ms after the last socket read. That does not itself contradict the 200 ms policy: the deadline is anchored to the original conservative source timestamp, not reset to 200 ms on packet arrival. Producer age, delivery time and clock uncertainty consume part of the source window. The PC header reports source-hold-us=200000; these reports do not establish an accidental retained 100 ms limit.

## What the two reports establish

1. **The second configuration is a practical success as reported by the user, with four brief recoveries still recorded.** The second PC report has exactly four suspensions and four completions. Its four intervals are 51.570, 65.000, 66.137 and 44.733 ms. These can coexist with the user's perception of smooth play. Android's Automatic recoveries 90 is cumulative across the earlier 86 and these four; PC fresh-input recoveries (current session) 4 is the appropriate current-session figure. The retained second-run timeline spans approximately 15 minutes from its first recovery to the deliberate menu stops; it is not a precise full-session start/end measurement.
2. **The PC-hotspot interruptions still form sustained clusters.** In the final complete retained cluster, epochs 78–88 contain 11 recoveries over 6.725846 seconds. Phone snapshots during several events show a running 16–17 ms sender and fresh 2–10 ms input publication. Repeated 309–457 ms return-feedback gaps and roughly 332–352 ms echo elapsed values are also recorded. These feedback/round-trip values are not direct forward-path radio measurements, but the expired usable-source leases and long recovery intervals explain the visible releases under a 200 ms source hold.
3. **Touch continuity appears improved in this physical test.** The user explicitly describes restoration at the current thumb position. Arm generation stays 1 through the first run's recovery snapshots, and both phone reports have empty bounded contact-clear histories. This supports the intended recovery behavior; it does not prove the cause of the earlier finger-lift symptom or guarantee that Android can never cancel a gesture. Actual UP/CANCEL/focus/background handling remains authoritative.
4. **The comparison changes more than the access point.** The PC changes from hosting a virtual hotspot path to operating as a Wi-Fi client, the access point/radio path changes, and the supported Windows media-streaming request becomes effective. Band, channel, power behavior and other radio conditions were not controlled here. The data therefore points toward the PC-hotspot configuration/adapter role as the next engineering target, without isolating a particular driver, radio mechanism or proving that the media-streaming request caused the improvement.
5. **There is no several-hundred-millisecond admission queue stall in these measured maxima.** Both receive rings show zero overflow. The retained first-run interruption records have a 32.550 ms queue maximum and 7.988 ms work maximum; the first report's later header maxima are 33.899 and 16.771 ms. The second header has 39.187 and 9.090 ms. These lifetime/stage measurements cannot isolate delay before the socket read and cannot exclude every scheduling/device issue. They do not justify another priority rewrite based on these reports alone.

## Scanning evidence

The second PC report records 15 WLAN scan-completion notifications, spaced 59.988513–60.017366 seconds apart, while the media-streaming query reports effective True. The nearest scan-completion differences for the four recovery starts are −47.614, +10.137, +17.821 and +12.936 seconds. Most scan completions have no nearby recorded recovery.

Thus an accepted streaming request is not proof that all scan notifications disappear, and a scan completion every minute does not establish the cause of each disturbance. Completion notifications do not measure scan start or radio airtime. This weakens a simple 'every 60-second scan causes the pauses' account; it does not prove scanning has no effect in hotspot mode. The first PC-hotspot mapping does not provide comparable native observations.

## Closures and late error: keep them separate from driving jitter

- **First-run TLS EOF:** Android reports CONTROL_READ EOFException, but its only manual-pause history entry is opening the connection menu. The PC retained tail ends with an authenticated Stop matching that menu event and contains no explanation for the later TLS closure. EOF establishes the stream ended; it does not establish a Wi-Fi radio disconnect or explain every earlier neutralization. RemoteReceiver.Serve still suppresses the caught termination reason.
- **Second-run worker error:** Wi-Fi receive worker stopped is logged 15.702593 seconds after the last menu-associated Stop, with armed=False/recovering=False. It therefore does not explain the four earlier driving interruptions or contradict the user's smooth-play report. ReceiveWorker.Process emits this message only when its stored exception is non-null, so it must not be dismissed as proven clean shutdown. The exception type/socket error and requested-shutdown state are not exported; actual socket failure versus a lifecycle/processing race remains unknown.
- **Host supervisor:** Neither retained report shows the earlier 'output host stopped progressing' failure. Its absence in these uploads is not proof that the separate 150 ms watchdog problem is fixed. That watchdog is unchanged.
- **Post-run phone status:** released WifiLock, ENGINE_PAUSED and WINDOW_FOCUS appear after closure/menu activity. They must not be retroactively assigned as causes of the earlier recoveries. The second run's final max feedback gap 132 ms belongs to a later arm/timing period; earlier frozen events retain gaps up to 238 ms and must not be overwritten by that smaller final maximum.
- **Epoch/Suspended/PacketAge:** These diagnostics can be observed during or after source expiry and recovery challenge transitions. A displayed Epoch rejection alone does not identify the initiating fault, and rejected packets must not renew the source lease.

## Engineering decision

Keep Android 0.3.8, Receiver 0.3.10 and the approved 200 ms policy as the current baseline. Preserve the second-phone hotspot result as a working reference configuration, not a requirement for the finished product. Do not increase the hold again or add a 500 ms neutral gate on the strength of these two runs.

The next software work should focus on the PC-hosted Mobile Hotspot path and exact termination diagnostics: report the selected virtual/physical adapter role and supported native controls accurately; retain a bounded sanitized TLS termination category; and retain the UDP worker exception category, SocketErrorCode when applicable, processing stage and shutdown-request state. Classify the actual failure before changing error handling or suppressing any exception. Keep native configuration calls and diagnostics out of the ingress path, and preserve the source/authentication/Stop rules. A future comparison that separates topology from the supported latency request would improve causal confidence; no new hardware or generic capture loop is requested by this assessment.

## Evidence and reproduction

Both uploaded PC logs are copied unchanged into verification/receiver-0.3.10/two-hotspots-2026-11-04/ in the updated source checkpoint, together with comparison.json and a distilled record of the user-supplied Android reports. SHA256 digests are in comparison.json. Recovery pairs use matching network epochs and monotonic pc-us timestamps; all 69 source lines were inspected. No app binaries or dependency versions were changed and no new automated build/test result is claimed.
