# Recovery correction build verification — 2 November 2026

Matched candidate: **Android Preview0.3.6/code9 + PC Receiver0.3.8**, recovery capability2. These are build-host results; new physical driving acceptance remains pending.

| Check | Result |
| --- | --- |
| Before regression | The new514ms clustered-interruption witness fails on the shipped0.3.7 Admission source; expected failure retained |
| Receiver/network suite | 111 passed, including the corrected cluster, real authenticated420ms unusable-source gap, unchanged neutral cutoff, fresh challenge source, finite recovery/flap budget,500ms reset, Stop precedence and lifetime counter retention |
| Android JVM suite | 64 passed, including the308ms recovery point with65ms returned-feedback age and6ms input age; repeated ACKs cannot extend the window; stale cached challenge data cannot drive |
| Independent Core suite | 21 passed; Core source files unchanged from the delivered0.3.7 checkpoint |
| Android build / lint | Successful;0errors/15warnings |
| Windows self-contained publish | Successful; tested Transport DLL matches package |
| Original Host/Core binaries | Retained byte-identical from0.3.7 baseline; runtime/backend/shared payloads unchanged |
| Package checks | PE headers/dependency versions, manifests, APK and ZIP CRC verified |
| Preview signature | Same installed Preview certificate; APK v2 verified |

APK: 4,592,791 bytes; SHA256 `790bb7261a322c52c2078e45f064f4e4cafebbed2a42529275d887d7aa633781`.  
Windows ZIP: 427 files; 63,631,134 bytes; SHA256 `4504b29d0611bb4a401fe85301d6e0078f983e67de4412f3114c9b97164b7984`.  
Signer SHA256 `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`.

The one-second bound is recovery eligibility while neutral, not active input validity, a hold timer or an added wait before recovery. Source/Host100ms, packet40ms, UI/sensor50ms and feedback/Host-progress150ms limits remain. The500ms healthy-input reset remains; the window now outlasts that reset period and accommodates observed385–394ms feedback gaps plus coordination margin. Fresh post-challenge input and a new neutral Host epoch remain mandatory. Neutral/status/Suspend frames cannot extend intent or active source life.

Real state transitions wake a coalesced control notification rather than waiting unnecessarily for the existing100ms control cadence. Steady-state packet rates are unchanged, and no periodic heartbeat was added. Peer capability2 plus exact advertised window/reset values reject mismatched old-policy peers. Completed recovery counters and epoch/state/remaining-budget snapshots survive session closure; event history remains bounded to32 entries. Disabled Resume text is accurate and no longer duplicated.

Build tools: .NET SDK10.0.403/runtime10.0.14, JDK17, Gradle8.11.1, AGP8.9.2, Kotlin2.1.20, SDK35/build-tools35.0.0. App dependencies and the input/render architecture are unchanged. The build host's initially incomplete SDK platform was reinstalled successfully before the final build. No credentials/signing keys, toolchains, generated binaries or crash dumps enter the source checkpoint.

Scope limits: real loopback TCP/TLS/UDP and the HostConnection/Core lease over a duplex stream are exercised; native Windows named-pipe/ViGEm/game execution is not claimed. Android JVM/layout compilation is not a physical phone system trace. Timing witnesses use documented synthetic clock/source bounds informed by this run; they are not an exact reconstruction of every original packet/clock. The approximately60-second physical disturbance remains unexplained. This candidate corrects the manual-latching/recovery policy and does not claim the radio buffering is fixed. Brief neutral dips can remain under100ms source cutoff; explicit Stop, background/cancel/hard faults and sustained interruption still latch.
