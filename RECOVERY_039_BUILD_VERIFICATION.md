# Recovery and feedback correction — build verification

4 November 2026, Africa/Casablanca. Matched candidate **Android Preview0.3.7/code10 + PC Receiver0.3.9**, capability3 / fresh-progress-v1. Build-host qualification passed; physical phone/Windows/game acceptance is pending.

| Check | Result |
| --- | --- |
| Receiver/network checks |136 passed; real loopback TLS/UDP, HostConnection/Core bridge, fresh-source cluster recovery, source/clock/auth/Stop rules,500ms blocked return feedback, return-only send error and native lifecycle/mapping checks |
| Android JVM checks |67 passed;0failures/errors/skips, including return-feedback loss with fresh input, missed intermediate grants, no timer renewal from epoch alone, stale source and cancellation races |
| Independent Core checks |21 passed; Core/Host source unchanged |
| Android build/lint |testDebugUnitTest, lintDebug and assembleDebug successful;0errors/15warnings |
| Android identity |Preview package com.drivebench.controller.preview;version0.3.7/code10;min26/target35;APK v2 verified; same installed Preview signer |
| Windows publish |self-contained win-x64 successful; zero compiler warnings/errors |
| Published Transport |byte-identical to tested Transport DLL |
| Windows Host/Core |original working binaries retained byte-for-byte |
| Native request qualification |mocked client vote/lifecycle/unsupported/mapping/failure tests and Windows ABI layout checks; actual WLAN calls and radio effect require native Windows validation |

APK: 4,592,791 bytes; SHA256 `20301eed4fa67c397683d024330ddb5285b050ce7db0aacbaf878085f24b8286`.  
Preview signer SHA256 `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`.  
Tested/published Transport SHA256 `e9339f8d0b61388c9716dad1766c8146b252a7ceca89bcdc1d861d040f0ea247`.

The100ms source/output policy is retained. Each continuous neutral interruption remains bounded to one second; a successful authenticated fresh post-challenge admission ends its episode. No unarmed neutral/status/Suspend/cached-source renewal. Repeated true recoveries no longer share the obsolete timer from the first glitch. The counter in authenticated ACKs proves completed progress even if Android missed the short armed state. Actual producer/sensor stalls still neutralize; explicit Stop/lifecycle/clock/driver faults retain their semantics.

The Windows request is scoped to the selected connection's demonstrated connected radio. Unsupported or ambiguous hotspot mapping remains unchanged. Native calls, callbacks and report export do not take the packet ingestion path. Release results are reported; accepted native requests are not proof of firmware benefit. The native Windows ViGEm/game path was not executed on this Linux build host. The full bridge is exercised with an actual HostConnection pump and Core lease over a duplex test stream. No GitHub commit/Actions/native hardware result is claimed.

Build tools: .NET SDK10.0.403/runtime10.0.14; complete JDK17; Gradle8.11.1/AGP8.9.2/Kotlin2.1.20; AndroidSDK35/build-tools35.0.0. The complete JDK and SDK were restored after the temporary build workspace reset. Existing app dependencies and Android low-latency lock/input-render lifecycle remain.

Primary API references consulted during implementation:

- https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/ne-wlanapi-wlan_intf_opcode
- https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlansetinterface
- https://learn.microsoft.com/en-us/windows/win32/api/wlanapi/nf-wlanapi-wlanregisternotification
- https://learn.microsoft.com/en-us/windows/win32/api/netioapi/nf-netioapi-getifstacktable
- https://learn.microsoft.com/en-us/windows-hardware/drivers/network/wdi-task-command-priority-and-existing-state

Detailed logs, APK identity/signature, XML test results, native mapping/lifecycle test source and package manifests are under verification/recovery-0.3.9/ in the source checkpoint. No build toolchains, signing keys, generated binaries or crash dumps are included in that checkpoint.
