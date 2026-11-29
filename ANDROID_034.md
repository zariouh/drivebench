# Android Preview 0.3.4 — Resume coordination and pause timing

**Use with Windows Receiver 0.3.4, unchanged.** This APK updates the existing DriveBench Preview installation with the same signing identity. It does not change the control layout.

## What changed

Android now uses one session coordinator for Paused, StopPending, ArmPending and Driving. An earlier armed PC view no longer permits a quick Resume before release is acknowledged. Acknowledgement publication and local intent transitions share one owner; an older disarm acknowledgement cannot clear a newer pending Resume.

Resume requires both acknowledged release and an authenticated echo of a neutral input from the current epoch. The sender keeps a bounded 128-entry metadata map so feedback can be matched to an actual neutral probe. The echoed probe's original phone send time must be within 100 ms, and repeated/old-epoch echoes cannot renew that proof. Fresh feedback, PC output/clock readiness and normal PC arming checks remain required.

After an arm grant, old control-generation snapshots cannot drive. The UI releases previous contacts and publishes the matching generation; the sender waits at most 50 ms for it and otherwise stops. A pending control acknowledgement is bounded to two seconds before disconnect/reconnect is required. These are permission-state bounds, not extensions to active input deadlines.

The native UI consumes the coordinator's complete state instead of mixing an older PC view with a later local intent. Focus/background/calibration-disabled snapshots carry explicit reasons; normal finger release remains neutral input without disabling the controller. First pause causes remain latched until a new accepted Resume request or connection attempt.

## Timing in Connection details

The report now includes bounded summaries of sender wake gaps, socket-send duration, UI age/generation/disabled reason, accepted-feedback age/gaps, echoed elapsed time and PC feedback residence. The latter is computed entirely from PC receive/send timestamps already present in feedback; echoed elapsed time uses phone timestamps. Neither is described as one-way radio latency. Six pause snapshots are retained, with no per-frame file/UI logging or credentials.

The existing Receiver 0.3.4 does not report its version in the welcome message. The phone explicitly says “not reported by this receiver”; an optional future version field is supported. No PC version is inferred from a phone screenshot.

## Wi-Fi latency request

The app requests Android's low-latency Wi-Fi mode on API 29+ only while the controller is foreground and connected. It releases the request on background/disconnect/destruction. The manifest adds the normal `WAKE_LOCK` permission for this Wi-Fi API; it does not acquire a CPU wake lock or run a background service.

Unavailable APIs/services and request failures do not block local pairing. Ownership is reported as held/released/failed; held ownership does not prove firmware activation or lower latency on crDroid. No internet-validation requirement was added. An active latency request can increase power use while connected.

## Install and try

1. Keep Windows **Receiver 0.3.4**.
2. Install **drivebench-android-preview-0.3.4.apk** over **DriveBench Preview**. It uses the same application ID and certificate; uninstalling is not needed.
3. Open the updated Preview app and verify **0.3.4**. Scan a fresh PC pairing QR, approve, wait for acknowledged neutral readiness, then tap Resume and make fresh touches.
4. Drive normally. If a genuine timing gap still pauses input, Connection → Connection details includes the retained reason and new timing snapshot. This update corrects the identified Android races and requests a latency mitigation; complete physical Wi-Fi/PC stability is still to be observed.

## Validation

**49 compiled JVM tests pass**, including 150 competing-thread iterations, actual coordinator regressions, original wire golden vectors and health boundaries. APK assembly and lint pass with **0 errors / 15 warnings**. Signature/application ID/version/API levels are verified. The installed Preview signing certificate matches; versionCode is 7.

Read **ANDROID_034_BUILD_VERIFICATION.md** for exact build evidence, compatibility and physical-test limits. The 100 ms PC source/host deadlines, 150 ms feedback/progress policy, 50 ms UI/sensor health, 40 ms PC packet admission, authentication/clock/epoch checks and fresh explicit Resume are preserved.
