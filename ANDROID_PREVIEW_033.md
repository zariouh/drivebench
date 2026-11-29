**Current PC update:** Receiver **0.3.1** is now the recommended pairing for this unchanged phone build. See **RECEIVER_031.md**. Compatibility with Receiver 0.3.0 described below remains historical; no new APK is required.

# DriveBench Preview 0.3.3 — retain the real pause cause

Use this phone build with the existing **Windows Receiver 0.3.0**. No PC package or driver change is needed.

The user has confirmed actual phone-controlled driving in LFS. Their new screenshot `1000051205.png` shows **Touch steering**, **PC · WI-FI**, **PAUSED**, **RESUME**, zero output and only “Stopped — tap Resume on the phone.” This confirms the generic status is insufficient to explain the intermittent interruption. It does not prove a particular Wi-Fi, sensor, touch or focus fault.

## Changes

- Preserve the first local pause cause until deliberate Resume: phone update delay, sensor update delay in Gyro mode, PC feedback delay, Android gesture cancellation, window focus loss, backgrounding, or an explicit menu/button action.
- Retain PC-originated disarm reasons when no local cause is recorded. The generic PC “Stopped” acknowledgement cannot overwrite an already recorded local cause.
- Show the retained cause at the bottom of the phone screen. Keep the last 12 pause records in process memory under **Connection → Connection details → Copy**, including measured update/feedback age when relevant. Opening that menu while already paused does not erase the existing cause. The complete report remains bounded to 7,000 characters and scrubs QR/credential-like text. Nothing is automatically uploaded.
- Latch the driving request off when freshness fails; a subsequent fresh frame before the PC acknowledgement cannot revive the previous request. Resume still clears all old contacts and requires fresh contact.
- Apply button backgrounds only when their appearance changes. Update text views only when their contents change and replace repeated Formatter work with integer percentage formatting.

The UI/sensor freshness limit remains **50 ms**, the PC-feedback limit **150 ms**, and the PC source lease **100 ms**. Protocol, certificate pinning, authentication, gesture cancellation, focus loss and manual re-arm behavior remain intact. Reduced allocation is an optimization, not proof that garbage collection caused this user's pauses. The physical interruption is not claimed fixed until this build has been used on the phone.

## Install and try

1. Install **drivebench-android-preview-0.3.3.apk**. Its launcher name is **DriveBench Preview** and its debug application ID is **com.drivebench.controller.preview**. It installs beside the original DriveBench 0.3.2.
2. In the preview's own App info → Wi-Fi & data usage, enable **Allow network access** / **Wi-Fi access** if crDroid leaves them disabled. Existing permission for the original app does not transfer to this separate app.
3. Leave the original phone app, open **DriveBench Preview**, generate a fresh QR in the existing PC receiver, scan/approve and Resume. Existing Windows Firewall permission applies to the unchanged receiver.
4. Drive normally. If it pauses again, the bottom line now reports a specific captured cause where available. The pause history remains available after Resume through **Connection → Connection details → Copy**.

## Signing and continuity

The original 0.3.2 development private key was not present in the recovered build workspace or source checkpoint. The preview uses a new development certificate and a separate application ID so the working original installation can remain available. It is not an in-place update of 0.3.2.

The preview development keystore is saved separately from source as **drivebench-preview-development.keystore**. Resolve that exact file in the user's saved files before rebuilding another preview. Set **DRIVEBENCH_PREVIEW_KEYSTORE** to its local path; the existing development defaults are store/key password `android`, alias `androiddebugkey`. Never publish this development key or put it in an external/public git repository. Production signing requires a separate managed release process. A CI build without this key does not share the delivered preview's update identity.

## Validation

See **ANDROID_033_BUILD_VERIFICATION.md** for actual assembly, JVM, lint, signature and artifact results. This document describes intended behavior; it does not substitute for native Android or in-game verification.

Primary rendering guidance: https://developer.android.com/develop/ui/views/layout/custom-views/optimizing-view . Android requires treating canceled pointers as lifted: https://developer.android.com/reference/android/view/MotionEvent .
