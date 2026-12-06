# DriveBench Receiver 0.3.44 · Artistic refinement

Receiver 0.3.44 is published as an isolated Windows prerelease. The downloadable package and screenshots were verified against the exact Windows test run.

| Identity | Revision |
| --- | --- |
| Required Windows reference · Receiver 0.3.42 / Host 0.3.33 | `55bfd90d933fc7165a508f0858db575b69496b87` |
| Published redesign used for this refinement · Receiver 0.3.43 / Host 0.3.33 | `498e04b50e4422ecc3e8cc19ed46337c86df1a37` |
| Approved functional proposal | `00a15c0` on `design/receiver-ui-proposal-v1` |
| WPF composition study | `30d6420e321f188873ef1c9460e4fbf169fb2b2c` |
| Refined Windows candidate · Receiver 0.3.44 / Host 0.3.33 | `74583a5f8faf7352a7b6e90524e40c9526a144d9` |

[Implementation branch](https://github.com/zariouh/drivebench/tree/integration/receiver-ui-redesign) · [Original proposal](https://github.com/zariouh/drivebench/tree/design/receiver-ui-proposal-v1) · [Previous design and engineering report](../receiver-redesign/README.md) · [Acceptance results](ACCEPTANCE.md)

## Three native WPF composition studies

| Study | What the Windows render showed |
| --- | --- |
| Open status · 736 × 480 DIP | The headline is the first thing to read. Phone and controller stay distinct across one shared divider band. A single column preserves that reading order at compact width. |
| Lightly grouped · 760 × 500 DIP | A single panel gives related facts strong grouping, but adds a visible perimeter around the same task and gives the status a heavier presence. |
| Connection column · 800 × 520 DIP | A side rail provides room for persistent connection detail but separates facts that are usually read together. Its extra width becomes especially apparent during healthy, idle driving. |

The shipped composition uses the 736 × 480 DIP open layout and retains the 424 × 380 DIP minimum when the Windows work area allows it. This gives the headings, interaction targets, and pairing instructions more room at everyday size. The window retains native chrome and uses one scrollable body with navigation and critical actions outside it. Below 550 DIP, phone and controller rows stack. At 424 DIP with default text, the code and instructions stay side by side. Very large text or a narrower available work area can stack pairing vertically while Cancel pairing stays in the footer. [Download the three compositions](DriveBench-Receiver-WPF-Composition-Studies.png) · [Native Windows study run](https://github.com/zariouh/drivebench/actions/runs/47649658885) · [Open](https://raw.githubusercontent.com/zariouh/drivebench/refs/heads/evidence/receiver-ui-47649658885/verification/receiver-ui/study-01-open.png) · [Lightly grouped](https://raw.githubusercontent.com/zariouh/drivebench/refs/heads/evidence/receiver-ui-47649658885/verification/receiver-ui/study-02-lightly-grouped.png) · [Connection column](https://raw.githubusercontent.com/zariouh/drivebench/refs/heads/evidence/receiver-ui-47649658885/verification/receiver-ui/study-03-connection-column.png)

## Design and refinement

The deep blue surrounds quieter midnight surfaces. Mint gives the drive-ready headline its visual position and is used sparingly on meaningful interactions. Amber and rose have different status glyphs and explicit text. A compact controller mark, DriveBench typography and the lighter Receiver label identify the app. The setup illustration appears where it explains the phone-to-controller concept. The healthy screen centers on **Controls active**, then reports the phone connection and Windows controller verification independently. The game still owns controller selection and bindings.

The first actual WPF render exposed the compact QR below the fold, a bright native scrollbar against the dark theme, and a steering bar whose fill could be mistaken for pedal travel. The next pass brought the QR into the initial viewport, pinned Cancel pairing to the footer, gave the body viewport a themed scrollbar and replaced the steering fill with a position marker on a centered scale. That render revealed the partially clipped Copy pairing text button and a tight footer at 200% text size. The final pass shortened the pairing instructions, reduced compact-only action spacing, aligned the first-line status glyph, and made the diagnostics disclosure visible when its status messages are empty. The QR uses a white background and the generator's quiet zone. Settings and Help use the same alignment and spacing, with the recording action grouped by its task. Button labels use balanced padding, central horizontal and vertical arrangement, wrapping at larger text sizes, and a keyboard focus ring. Check controls is collapsed by default and shows current observed Windows output when available.

| Token | Dark | Light |
| --- | --- | --- |
| Window / chrome | `#101820` / `#121D26` | `#F2F6F8` / `#F8FAFB` |
| Surface / control | `#16232D` / `#1C2C37` | `#FFFFFF` / `#E7EFF3` |
| Primary / supporting text | `#EDF3F7` / `#B0BCC8` | `#172C3B` / `#435D6D` |
| Structural divider / interactive outline | `#2C3C48` / `#617987` | `#CBD8DF` / `#6C8793` |
| Accent / accent label | `#87DCC3` / `#102820` | `#165D50` / `#FFFFFF` |
| Verified / warning / failure | `#87DCC3` / `#F0CA8A` / `#F1A8AE` | `#176350` / `#815013` / `#94374A` |
| Keyboard focus | `#A4D2EE` | `#125B97` |

The type scale is 32 DIP status, 25 section, 19 wordmark, 15 instruction, 14 body and action, and 13 supporting information. Segoe UI Variable Text falls back to Segoe UI. Standard actions have a 40 DIP minimum height, 14 DIP horizontal and 8 DIP vertical padding, and a 6 DIP corner radius. The regular and compact gutters are 26 and 15 DIP. The primary button label measures 9.70:1 against mint and 7.73:1 against dark green. Supporting text on the window measures 9.27:1 dark and 6.38:1 light. Windows high-contrast resources come from system brushes. The rendering fixture exercises resource selection. Real Windows theme switching and Narrator are tracked separately.

[Final XAML and resources](https://github.com/zariouh/drivebench/tree/74583a5f8faf7352a7b6e90524e40c9526a144d9/src/DriveBench.Receiver) · [First Windows refinement renders](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-47650110975/verification/receiver-ui) · [Final Windows render and application gates](https://github.com/zariouh/drivebench/actions/runs/47651014785)

## Functionality and ownership

The connection and recording architecture is inherited from the completed 0.3.43 implementation. The 0.3.44 source comparison shows no changes under Android, Host, Core or Transport. Pairing and saved preferences retain the same backing store and wire format. The UI work changes where information and actions appear, while the owners below retain authority.

| Capability | Owner and precondition | Presentation and verification |
| --- | --- | --- |
| Connection preparation, adapter discovery, Stop and change | `MainWindow.Connection.cs`, `ReceiverAdapters` and `ReceiverPreferences`. Preparation revalidates transport, adapter and network identity. An explicit Stop persists until Start or a new run. A change that retires an active listener requires confirmation. | First launch and Settings. Packaged remembered-listener test and native identity/matching tests. |
| QR invitation, copy, cancellation and expiry | `MainWindow.xaml.cs`, `MainWindow.Presentation.cs` and `RemoteReceiver`. A listener owns a time-limited invitation. Cancellation and expiry revoke the token through its existing owner. | Contextual pairing page, fixed Cancel action. Production TLS tests plus packaged interaction evidence. |
| Reconnect, disconnect, forget and identity renewal | `RemoteReceiver` and `TrustStore`. Disconnect preserves trust. Forget and renewal use separate actions and established guards. | Main session and Settings → Saved phones. Persistent trust, pairing and reconnect suite. |
| Controller readiness, verification and automatic activation | The Receiver owns network admission and neutral proof. The Host owns submission and observation. The display projects independent facts from the Receiver and current Host epoch. | Main facts and Help. Windows safety and readback tests, WPF warning states, authenticated active-window run. |
| Recovery, minimize, normal window closure and Host retirement | The existing Receiver supervision tick drives recovery. Minimize skips visual work. Shutdown retires operational state before process replacement. | Native title bar and live recovery status. Active Windows minimized fault and retirement tests. |
| Recording and Windows diagnostic export | Recording setup is scoped to a fresh process before Host startup. Bounded shutdown and process exclusion precede relaunch. Windows diagnostics are a separate action. | Help & diagnostics. Package verification starts/stops recording and checks contained files and actual destination. Coverage of native diagnostic Save is recorded separately. |

See [individual acceptance results](ACCEPTANCE.md) for remaining checks. The Host still uses the production precise movement timer with managed fallback, dedicated native IPC, targeted upfront loop optimization and default Host tiering. The Receiver retains dedicated feedback and its own tiering suppression. Appearance changes do not select an execution mode.

## Actual Windows captures

[Native WPF overview](DriveBench-Receiver-WPF-Overview.png) · [Extracted 0.3.42, 0.3.43 and 0.3.44 windows side by side](DriveBench-Receiver-WPF-Before-and-After.png) · [Native 0.3.44 startup and recording evidence](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-packaged-47651014785/verification/packaged-ui)

Receiver 0.3.42 reserved space for a QR and put setup and administrative actions in the same row. Receiver 0.3.43 introduced contextual setup and temporary pairing, remembered preparation and a quieter footer. Receiver 0.3.44 brings the headline into the open layout, uses clear phone and controller rows, and makes the narrow pairing layout easier to use. The native package comparison was taken in the setup state. The gallery uses controlled states for active driving, warnings and the real WPF appearances.

## Native integration results

The exact packaged root executable opened in paths with spaces and Unicode. UI Automation completed both recording restarts, confirmed the recorded profile, exited normally, and verified both automatic preparation on a remembered Windows network and deliberate Stop. The packaged check recorded SHA-256 `5a3a8a757d74415b44b2c4698cf2ad26fde8c39340ff84ba4ebf3ae479051d38`. A short cold idle sample saw 92.1 MB / 495 handles for 0.3.43 and 93.1 MB / 501 handles for 0.3.44, with 18 threads in both. The samples lasted five seconds and captured 109.4 ms and 46.9 ms of CPU time respectively. Short CPU samples are sensitive to startup and runner scheduling. [Extracted-package check](https://github.com/zariouh/drivebench/actions/runs/47651014785/job/146088471747)

The Windows suite verified actual packaged Receiver JIT behavior and Host precise-timer startup with recording enabled and disabled. Deadline, new-input wake, late-wake, cancellation, creation failure, arm failure and managed fallback cases passed. All 600 native retirement cycles passed (300 IPv4 and 300 IPv6, maximum observed 5.544 ms). The build also passed continuing regression checks for IPC, watchdogs, feedback, receiver lifecycle, USB negotiation and Start/Menu. The CLR probe confirmed that an explicitly imposed external override when opening the child executable directly can affect its JIT. The normal root launcher preserved Receiver policy under the stale settings case. [Windows build and regression](https://github.com/zariouh/drivebench/actions/runs/47651014785/job/146086844142)

The active WPF test used real authenticated loopback UDP, native named pipes and the packaged separate Host with a dry-run controller. The process resources include the synthetic peer. Every offered input sequence advanced admission during the four active test intervals. Theme changes and navigation caused bounded layout work. Minimize had zero layout updates while controls continued. A forced Host exit while minimized was followed by successful replacement, and normal Receiver close retired that replacement. [Exact-source WPF workload](https://github.com/zariouh/drivebench/actions/runs/47651014785/job/146088471741)

| UI workload | Seconds | Offered / admitted | Layout updates | Process allocated | Working set | Handles / threads |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Listening | 5.05 | 0 / 0 | 1 | 0.43 MB | 103.6 MB | 585 / 27 |
| Active | 12.04 | 722 / 722 | 0 | 1.31 MB | 107.4 MB | 795 / 31 |
| Minimized | 12.03 | 723 / 723 | 0 | 1.27 MB | 109.0 MB | 795 / 31 |
| Preview | 12.01 | 721 / 721 | 2 | 1.33 MB | 109.4 MB | 797 / 31 |
| Navigation and theme changes | 12.04 | 722 / 722 | 9 | 11.87 MB | 116.6 MB | 793 / 32 |

A second live WPF run refreshed adapters in the actual connection-settings view without rebinding the authenticated listener. All 364 offered sequences arrived in the 6.05-second measurement. It forced the previous Host to exit with Settings and a modal confirmation open. The replacement became ready without dismissing the modal or changing pages. Receiver closure retired that replacement. [Connection settings and modal recovery](https://github.com/zariouh/drivebench/actions/runs/47652176943/job/146090505292)

### Warmed packaged Windows windows and additional actions

Two 25-second measurements per extracted package followed a 12-second settle. The 0.3.43 working set was 103.8–104.5 MB, and 0.3.44 used 105.1–105.4 MB. CPU time was 0 ms in both reference samples and 0 ms and 31.25 ms in the refinement samples, equivalent to 0.125% of one core in the nonzero sample. Handle and thread counts declined during all four samples. Time to the window was 558–710 ms and 561–637 ms, respectively. This measures the tested runner's warmed idle behavior.

UI Automation separately confirmed deliberate Stop and Start, generated a real invitation, copied its pairing text and cancelled it. It also opened and dismissed the native diagnostic Save dialog, then verified ordinary window closure. The initial probe tried to close the owner while the dialog was still being dismissed and timed out. Waiting until the native dialog closed and the owner re-enabled resolved the probe. Completing a filesystem save through that dialog remains outside this coverage. [Packaged interaction and idle evidence](https://github.com/zariouh/drivebench/actions/runs/47651824120/job/146089387068)

### Direct comparison with the required 0.3.42 reference

Two alternating 60-second recorded trials per build used the unchanged published 0.3.42 ZIP and the exact 0.3.44 package. Both ran the same authenticated 60 Hz workload on one hosted Windows runner, with their own packaged dependencies and separate native-pipe Host. The controller backend was dry-run. [Matched 0.3.42 → 0.3.44 comparison](https://github.com/zariouh/drivebench/actions/runs/47651600255/job/146088677549)

| Metric | 0.3.42 precise-wait reference | 0.3.44 |
| --- | ---: | ---: |
| Recorded fresh-update intervals | 7,204 | 7,204 |
| Fresh-update P99 | 15–20 ms | 15–20 ms |
| Fresh-update intervals ≥20 ms per 1,000 | 0 | 0 |
| Longest fresh-update interval | 18.244 ms | 19.271 ms |
| Receiver admission-queue P99 | Below 0.100 ms | Below 0.100 ms |
| Receiver admission-queue maximum | 5.236 ms | 4.028 ms |
| Frame-to-Host-read P99 | Below 0.100 ms | Below 0.100 ms |
| Frame-to-Host-read maximum | 1.272 ms | 1.278 ms |
| Armed packet-age rejection, queue overflow and recovery | 0 | 0 |
| Receiver working set sampled at trial endpoints | 49.9–50.2 MB | 50.1–50.6 MB |

The modest difference in the single longest interval is inside the same ordinary interval bucket. None of the four runs observed a fresh gap at the 20 ms threshold. The separate five-minute runs against 0.3.43 increase the sample coverage, and the active WPF workload checks the effects of user interface activity. These are software timings. Real USB and game response require the physical check below.

### Matched comparison with the last published redesign

Each build ran two 60-second recorded trials, a 30-second recording-disabled trial, and a five-minute recorded trial in the same hosted Windows job with authenticated 60 Hz input and the dry-run controller. The five-minute figures include the related capture samples around the active interval. Both recording-disabled runs produced no compact CSV. The paired recorded trials had zero omissions and overwrites in the reported lanes.

| Five-minute trial | Published 0.3.43 | Final 0.3.44 |
| --- | ---: | ---: |
| Fresh controller intervals | 18,024 | 18,032 |
| Fresh interval P99 | 15–20 ms | 15–20 ms |
| Gaps ≥20 ms per 1,000 fresh intervals | 0 | 0.0555 |
| Longest fresh and all-output interval | 18.061 ms | 22.980 ms |
| Longest UDP socket-read interval | 18.075 ms | 22.976 ms |
| Queue P99 / maximum | <0.100 / 5.671 ms | <0.100 / 6.409 ms |
| Acceptance-to-write P99 / maximum | <0.100 / 2.287 ms | <0.100 / 2.557 ms |
| Pipe-write maximum | 0.132 ms | 0.109 ms |
| Frame-to-read P99 / maximum | <0.100 / 1.461 ms | <0.100 / 1.630 ms |
| Eligible-movement-to-selection maximum | 0.241 ms | 0.249 ms |
| Retained post-wake execution maximum | 0.002 ms | 0.002 ms |
| Dry-run controller submit maximum | 0.051 ms | 0.026 ms |
| Verification maximum | 0.217 ms | 0.136 ms |
| Feedback generation-to-worker P99 / max | <0.100 / 2.216 ms | <0.100 / 2.291 ms |
| Feedback generation-to-send ≥10 ms / ≥50 ms | 57 / 2 of 5,054 | 55 / 15 of 5,057 |
| Feedback send-deadline lateness ≥10 ms / ≥20 ms | 35 / 0 of 5,054 | 37 / 1 of 5,057 |
| Replaced feedback states | 2 | 2 |
| Receiver process CPU time / working set | 140.6 ms / 33.6 MB | 125.0 ms / 33.8 MB |
| Receiver managed allocations | 26.60 MB | 26.64 MB |
| Receiver collections Gen 0 / 1 / 2 | 1 / 0 / 0 | 1 / 0 / 0 |
| Rejections, queue overflows and automatic recoveries | 0 | 0 |

Across the three recorded trials per build, fresh gaps of at least 20 ms were 0 / 25,228 and 1 / 25,237, or 0 and 0.0396 per 1,000. In the candidate's five-minute trial, the single ≥20 ms fresh interval was accompanied by a single socket-read interval of nearly the same length. Feedback generation-to-send includes intentional pacing. Its ≥50 ms observations increased in that candidate run, while worker dequeue P99, coalescing and the ≥10 ms send-deadline rates were close. Neither build had a generation-to-send interval of 50 ms in the two one-minute trials. The matching movement distributions, unchanged worker code and single exceptional candidate movement interval do not establish a material movement regression. The resource and feedback tail results are measurements of this workload and runner. [Windows comparison job](https://github.com/zariouh/drivebench/actions/runs/47651014785/job/146088471803) · [Full timing, runtime and resource summaries](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-metrics-47651014785/verification/receiver-art-direction/windows-metrics)

### Intermediate timing anomaly

One 60-second run at the earlier refinement commit `13615b0bf7758d375f42f383b3f9c9b214846ddf` recorded 251 fresh gaps of at least 20 ms in 3,603 intervals, or 69.66 per 1,000. The Receiver socket-read lane had the same count and distribution. The maxima were 27.578 ms at ingress and 27.576 ms at output. Admission queue, IPC write scheduling and frame-to-read P99 each remained below 0.100 ms, and the assessed lanes had zero omissions and overwrites. The comparable intermediate five-minute run recorded zero 20 ms gaps in 18,026 fresh intervals.

The earliest measured timing variation was already present at Receiver socket read. The experiment ran the packaged transport without WPF rendering. These captures locate the anomaly upstream of admission and output selection. They leave the specific source of the socket-read interval shift unresolved, including the synthetic sender's schedule and the receive worker's scheduling. Neither exact final trial against the 0.3.42 baseline reproduced it. [Intermediate timing evidence](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-intermediate-47650110975/verification/receiver-art-direction/intermediate-timing)

## Download and release verification

The published source is `74583a5f8faf7352a7b6e90524e40c9526a144d9`. The Windows ZIP is `5a3a8a757d74415b44b2c4698cf2ad26fde8c39340ff84ba4ebf3ae479051d38` SHA-256. Verification used the actual GitHub downloads and checked the same ZIP digest recorded by Windows, all 431 internal file hashes, all 432 ZIP entries, the distinct .NET 10.0.14 runtime configs and all 33 screenshots byte for byte. Existing release assets match the pre-publication inventory. This candidate is for physical validation before promotion.

[Windows ZIP](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.44/DriveBench-Windows-Receiver-0.3.44-Host-0.3.33-x64.zip) · [33 actual WPF screenshots](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.44/DriveBench-Receiver-WPF-Screenshots.zip) · [SHA-256 inventory](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.44/SHA256SUMS.txt) · [Release](https://github.com/zariouh/drivebench/releases/tag/windows-receiver-redesign-v0.3.44) · [Publish workflow](https://github.com/zariouh/drivebench/actions/runs/47653170484) · [Downloaded asset verification](release-verification.txt)

## Hardware verification and rollback

Close the prior Receiver, extract the complete ZIP beside it, and open `DriveBench.exe`. Keep the existing Android 0.3.61-phase6 APK and saved pairing. Reconnect over direct USB. Check centered steering and pedals in Check controls, then drive using touch and gyro. Check minimize, disconnect and reconnect, and ordinary closure. A live ViGEm/game test, actual system scaling and high-contrast switching, Narrator and the full diagnostic Save flow remain separate from hosted automation.

For present-day rollback, close 0.3.44 and run the existing 0.3.43 extraction. The original Windows precise-wait package remains available as a second rollback. [Receiver 0.3.43 / Host 0.3.33](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.43/DriveBench-Windows-Receiver-0.3.43-Host-0.3.33-x64.zip) · [Receiver 0.3.42 / Host 0.3.33](https://github.com/zariouh/drivebench/releases/download/windows-precise-wait-v0.3.42/DriveBench-Windows-Receiver-0.3.42-Host-0.3.33-x64.zip)
