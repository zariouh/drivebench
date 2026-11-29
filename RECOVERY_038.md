# DriveBench recovery correction — Android0.3.6 + Receiver0.3.8

Update both apps together. Close the old PC receiver, extract the entire new Windows ZIP into a new folder and run DriveBench.Receiver.exe. Install the APK over DriveBench Preview, pair with the new receiver, then tap Resume once and make a fresh touch.

This candidate corrects a recovery-policy defect exposed by the previous run: a300ms recovery budget ended before500ms of healthy input could reset it. It also allows more coordination time for the observed385–394ms feedback gaps. Recovery eligibility is now bounded to one second while output is neutral; the independent100ms active-source/Host neutralization deadline is unchanged.

Eligible recovery uses only genuinely fresh authenticated post-challenge controls and a newly acknowledged neutral Host epoch. Actual source/input freshness limits are unchanged. No heartbeat, cached timestamp refresh, input-hold extension or extra hardware is used. Explicit Stop, background/focus/cancel, hard faults and prolonged/unstable outages still require Resume. Existing input/render separation and WifiLock lifecycle remain.

Recovery state changes now notify the existing control channel promptly; completed recoveries and lifetime counters are preserved in the PC report. Paused instructions show the current available action accurately.

Drive normally over the same Wi-Fi for the comparison. The previous run had four automatic recoveries but remaining manual pauses; the roughly one-minute network/system disturbance remains unexplained. This update targets the manual-latching behavior. Brief neutral dips can remain under the100ms cutoff. Native results for this candidate are pending; see RECOVERY_038_BUILD_VERIFICATION.md for build-host evidence. Keep the previous matched0.3.5/0.3.7 artifacts as the comparison baseline.
