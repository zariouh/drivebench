# Android0.3.4 Wi-Fi lock review — 1 November2026

**Priority3 is already implemented in the installed Android Preview0.3.4.** The user's report says `Wi-Fi low-latency request: held; platform/firmware effect unverified`. No new lock or duplicate APK is needed to implement that same requirement.

| Requirement | Existing implementation |
| --- | --- |
| Exact mode | WifiLatency.kt uses WifiManager.WIFI_MODE_FULL_LOW_LATENCY on API29+ |
| Lock ownership | Non-reference-counted; ScopedWifiLease serializes state and avoids duplicate acquisition |
| Foreground and connected | MainActivity.onResume marks foreground; PhoneLink enables connected eligibility after session/UDP setup; both predicates required |
| Background | MainActivity.onPause stops/disconnects and marks foreground false, releasing the lock |
| Disconnect/network loss | PhoneLink.disconnect/end recompute current session ownership and release |
| Destruction | MainActivity.onDestroy → PhoneLink.destroy → disconnect and WifiLatency.close |
| Screen | Existing FLAG_KEEP_SCREEN_ON while the activity is displayed |
| Required acquisition permission | WAKE_LOCK declared in the manifest; no CPU wake lock or background service added |
| Failed/unsupported acquisition | Reported without blocking local pairing; no busy retry loop |

Source files: android/app/src/main/java/com/drivebench/controller/{WifiLatency.kt,ScopedWifiLease.kt,PhoneLink.kt,MainActivity.kt}, and android/app/src/main/AndroidManifest.xml. Existing LinkTimingAndWifiTest covers idempotent acquisition/release, background/disconnect/destruction, unsupported/security failure and stale callback ownership. Historical Android0.3.4 build evidence records49 passing JVM tests. This review does not claim a new Android build/test run or native framework qualification; all40 archived Android files remain byte-identical.

## What held establishes

The app successfully acquired a framework WifiLock. It does not independently prove the active vendor driver/HAL/firmware mode or measured packet latency. Android's API documents access-point connection, foreground app and screen-on conditions. AOSP documents driver/vendor-HAL implementation requirements and implementation-specific optimizations. Acquiring the same lock a second time does not establish that those conditions or vendor behavior changed.

The user's six frozen sender snapshots are timely but do not isolate physical radio buffering versus access-point behavior, inbound PC processing or conservative mapped packet age. We should not promise an OS/radio fix solely from the lock report.

## Explicit user constraint

No periodic network heartbeat is added. The proposed independent status-heartbeat experiment was withdrawn before delivery. Existing admitted full-state controls and existing bounded status responses remain; no heartbeat, repeated neutral packet or networking timer may silently renew stale active input. All original freshness limits and explicit Resume remain.

## Official references checked

- [Android WifiManager API: WIFI_MODE_FULL_LOW_LATENCY](https://developer.android.com/reference/android/net/wifi/WifiManager#WIFI_MODE_FULL_LOW_LATENCY)
- [AOSP: Wi-Fi low-latency mode](https://source.android.com/docs/core/connect/wifi-low-latency)

The API request is implemented. Native effect on Realme GT Neo2/crDroid Android15 remains unverified. No blanket claim that the vendor ignored the request, no root command and no system/security setting change is made.
