# DriveBench Receiver 0.3.45 design-system review

## Baseline

The comparison package is published Receiver 0.3.44 / Host 0.3.33 at `74583a5f8faf7352a7b6e90524e40c9526a144d9`. Its ZIP SHA-256 is `5a3a8a757d74415b44b2c4698cf2ad26fde8c39340ff84ba4ebf3ae479051d38`. The design branch retains the subsequent repository Skills and project-guidance commit `73a69526303daa7328e2426ab21b1d845e2be23d`. The existing Android and Host are the compatibility reference. [0.3.44 engineering report](../receiver-art-direction/README.md) · [0.3.44 acceptance](../receiver-art-direction/ACCEPTANCE.md) · [0.3.44 package](https://github.com/zariouh/drivebench/releases/tag/windows-receiver-redesign-v0.3.44)

## Diagnosis and composition

The earlier choices were large chiefly because their layout stretched equal columns around short labels. The template also imposed large padding and semibold emphasis on nearly every action. The full-width appearance picker had an explicit width despite three short options. Page-level dimensions and spacings accumulated independently, helped by a body that could scroll. Native Windows chrome and a separate product header both carried the application identity.

The redesign uses content-sized controls, one integrated caption and a shared bounded alignment column. Its window footprint is 36% smaller than 0.3.44. The transport choices stay visible side by side because they change the setup instructions. Appearance uses a compact drop-down because changing theme is occasional and the current choice is the only value people need when the control is closed. The three native studies compared landscape, near-square and portrait arrangements across setup, pairing, driving, controls and Settings. Landscape makes the side-by-side QR efficient but lets short facts spread apart. Portrait gives the QR its own vertical space and consumes the most work-area height. Near-square retains the QR relationship and fits a tighter footprint. Final window dimensions are 528 × 428 DIP, with further fitting to the monitor work area. The theme retains midnight blue and restrained mint. Colored status symbols sit beside neutral headings, boldness is reserved for hierarchy, and ordinary labels and narrative type remain comfortable to scan. [Windows composition study](https://github.com/zariouh/drivebench/actions/runs/47665127496)

The native gallery exposed a light-mode foreground inheritance defect on mint-family primary actions. Explicitly binding the common label renderer to the semantic foreground corrected it. After the initial application pass, a native resource check identified a number where WPF required a GridLength. A larger-text check then exposed a status heading that constrained the page below it and a QR expiry label that took space from instructions. Typed resource values, moving the heading onto the section layout, and giving large-text QR and instructions complete sections addressed the underlying causes. Normal-size pairing stays side by side. An extra 200% text case used a 528 × 344 DIP window. The first scan section needed 256 DIP in a 226 DIP body, and the recording confirmation measured 438 × 502 DIP. The short layout keeps QR and expiry on one page and instructions and Copy on another. It uses a lighter title role in the short instructions and omits the repeated transport label there. The confirmation uses a wider monitor-bounded layout with the same body text and actions. Its measured size was 660 × 321 DIP. [Original short-window findings](https://github.com/zariouh/drivebench/actions/runs/47671444924) · [Corrected scan and dialog](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-47671753656/verification/receiver-ui) A final review found that the Appearance menu's selection background mapped to the same brush as its unselected items in high contrast. The shared menu now marks the current option with a check and gives the highlighted row its own outline.

## Final design tokens

The source palette stores one value per theme and maps to Windows system brushes in high contrast. The shared WPF templates consume those roles directly.

| Role | Dark | Light |
| --- | --- | --- |
| Window and integrated caption | `#101820` / `#121D26` | `#F2F6F8` / `#F8FAFB` |
| Surface and control | `#16232D` / `#1C2C37` | `#FFFFFF` / `#E7EFF3` |
| Primary and supporting text | `#EDF3F7` / `#B0BCC8` | `#172C3B` / `#435D6D` |
| Divider and outline | `#2C3C48` / `#617987` | `#CBD8DF` / `#6C8793` |
| Accent and primary-button label | `#87DCC3` / `#102820` | `#165D50` / `#FFFFFF` |
| Success, warning and failure ink | `#87DCC3` / `#F0CA8A` / `#F1A8AE` | `#176350` / `#815013` / `#94374A` |
| Focus outline | `#A4D2EE` | `#125B97` |

Segoe UI Variable Text with Segoe UI fallback sets the common type. The main status is 29 DIP, or 24 DIP in compact layouts. Page headings are 23 DIP, branding 16 DIP, ordinary instructions and action labels 14 DIP, and supporting information 13 DIP. Base body and button text use normal weight. Primary actions and headings carry semibold weight. All roles follow Windows text scaling. The shared gutter is 24 DIP and reduces to 12 DIP in a compact composition. Related lines use 4 DIP, related items 8 DIP and groups 16 DIP. The 420 DIP content measure aligns each page. Standard actions use a 34 DIP minimum, 12 × 5 DIP padding and 6 DIP corner radii. The caption is 40 DIP tall at normal text size with 44 DIP-wide caption controls. [Shared XAML and palette specification](https://github.com/zariouh/drivebench/blob/babfb4baf0a1090148765f4ce07ed7f8c626e9a3/docs/RECEIVER-DESIGN-SYSTEM.md)

## Workflow ownership

| Workflow | Placement and behavior |
| --- | --- |
| Setup, validation and explicit preparation | The main page shows compact transport choices. A paged adapter chooser selects an actual enumerated adapter. The existing remembered-binding, discovery, preparation and stop paths keep their authority. |
| Pair, copy, cancel and reconnect | The existing actual QR generator and invitation lifecycle serve a dedicated pairing view. A large-text layout can page complete instructions separately from the code. Saved pairing and trust remain with the existing store. |
| Driving, controller warnings and controls preview | The main status shows the current authority, connection and Windows verification separately. A focused preview uses the existing observed report while visible. The 0.3.44 USB-loss fixture supplied the loss flag without a bound USB adapter. The production listener retains its bound adapter until retirement. This explains the fixture's Local network label, and no equivalent live discrepancy was reproduced. The new presentation carries the USB-loss fact through to the summary and Check connection action, so the visible facts agree even in the controlled fixture. |
| Settings, saved phones and confirmation | Appearance has three bounded choices. Saved phones advance one item at a time and address exact trust IDs for revocation. Existing destructive confirmations remain in place. |
| Diagnostics, timing recording and build information | Help reaches troubleshooting, export, timing and build information. Restart-based timing uses the established shutdown and relaunch path. Long diagnostic output can be copied or exported. |
| Minimize, dialogs and close | WindowChrome supplies native caption dragging and system commands. The shell and modal confirmation share caption and button styles. Operational recovery and the Host retirement path retain their existing owners. |

## Verification boundaries

Controlled WPF fixture captures exercise real controls and the native HWND. Packaged Windows checks use the extracted root executable. Live authenticated Windows regression workloads use a dry-run controller for reproducibility. Physical Android, gameplay, driver and system accessibility checks have a separate scope from this hosted Windows evidence.

## Evidence index

| Evidence | Source |
| --- | --- |
| Exact integration revision | [`babfb4baf0a1090148765f4ce07ed7f8c626e9a3`](https://github.com/zariouh/drivebench/tree/babfb4baf0a1090148765f4ce07ed7f8c626e9a3) |
| Common type, spacing, palette and semantic controls | [Design system specification](https://github.com/zariouh/drivebench/blob/babfb4baf0a1090148765f4ce07ed7f8c626e9a3/docs/RECEIVER-DESIGN-SYSTEM.md) |
| Three native compositions, same DPI and visual language | [Composition study overview](./DriveBench-Composition-Studies.png) |
| Primary and secondary native application states | [Short work-area captures](./DriveBench-Short-Work-Area.png) · [State overview](./DriveBench-Receiver-Native-Overview.png) · [Individual Windows screenshots](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-47671753656/verification/receiver-ui) |
| Actual hover and press plus keyboard focus in dark and light | [Component gallery](./DriveBench-Shared-WPF-Controls.png) · [Shared WPF component states](https://github.com/zariouh/drivebench/tree/evidence/receiver-045-gallery-47669576471/verification/receiver-design-045/gallery-states) · [Supplemental workflow](https://github.com/zariouh/drivebench/actions/runs/47669576471) |
| Windows architecture, regressions, package checks and timing | [Exact-source Windows workflow](https://github.com/zariouh/drivebench/actions/runs/47671753656) |
| Paired native Receiver workload | [Same-runner WPF verification](https://github.com/zariouh/drivebench/actions/runs/47669852447) |
| Findings by acceptance gate | [Acceptance checklist](ACCEPTANCE.md) |

The first exact-package Host probe encountered a Windows sharing violation while reading the Host's append-only startup log. The Receiver launches had already passed. The test now reads with concurrent sharing and searches for the expected process and runtime record within the original deadline. The correction only changes the engineering probe. [Original failure log](https://github.com/zariouh/drivebench/blob/evidence/receiver-045-first-host-failure/verification/receiver-design-045/windows-failure/host-check.log) · [Test correction](https://github.com/zariouh/drivebench/commit/378a66db7ce827986634d8f428c9870099f1b5a2)

## Accessibility and source boundaries

The ordinary dark and light text pairs measure at least 13.23:1 for primary text and 6.38:1 for supporting text. Primary action labels measure 9.70:1 in dark and 7.73:1 in light. Ordinary secondary actions measure 12.81:1 and 12.36:1. Destructive labels measure 7.30:1 and 6.09:1. These are WCAG relative-luminance calculations for the chosen palette pairs. The native fixture verifies the actual foreground brushes, accessible names and initial keyboard focus. Native captures include compact windows, both themes, the controlled high-contrast palette, and sections at 150% and 200% text size. Actual operating-system contrast theme switching, Narrator and Windows multi-monitor/scale gestures still need an interactive desktop check.

The Host, Android, Core and Transport sources match the published 0.3.44 baseline. The product keeps Receiver-only tiering suppression, permanent precise wait with managed fallback, dedicated IPC and feedback, verified controller output, and separate process ownership. The Receiver version is 0.3.45 and the Host remains 0.3.33. The existing Android 0.3.61-phase6 app and pairing can be used with either Windows package.

## Extracted package and active recovery

The actual 0.3.44 and 0.3.45 launchers were extracted to fresh paths containing spaces and Unicode. The 0.3.45 root launcher opened on Windows, bound the remembered Windows adapter and network, completed both recording restarts and exited normally. Windows regression also launched the packaged Receiver directly. The extracted candidate reports Receiver 0.3.45-preview, Host 0.3.33-optimized-loop, and the exact source above. Its SHA-256 is `99365a107929442c3a702c6bd4c03e1630bc39b7682c67ef68f866c944559402`. [Extracted-package identity and captures](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-packaged-47671753656/verification/packaged-ui) · [Before and after](./DriveBench-Receiver-Before-and-After.png)

The normal package exercised precise timer creation with recording both on and off. Windows observed optimized Receiver JIT events and quick-JIT Host events. Native movement-spacing cases covered deadline accuracy, cancellation, new input, late wake, both failure modes and resource release. The UDP retirement regression completed 300 IPv4 and 300 IPv6 cases in 5.978 seconds, with a 4.783 ms maximum retirement and confirmation that both worker threads exited. The tests also exercise IPC and feedback contention, watchdog, persistent trust, neutral safety, authenticated Xbox Start/Menu and USB lifecycle. [Windows package and regression job](https://github.com/zariouh/drivebench/actions/runs/47671753656/job/146152259197)

The exact native WPF fixture maintained authority and continued delivering movement at 60 Hz while visible, minimized, showing Check controls, changing themes and inspecting adapters. Minimized layout updates were zero in 12.01 seconds, versus one visible and one while the preview was open in approximately 12-second windows. Accepted sequence advanced 721 while minimized, 722 while visible, 722 in preview, 722 during Settings/theme actions and 363 during six seconds of adapter inspection. This measures sequence progress and window behavior. The state changed as requested through actual WPF controls. The same Receiver instance remained bound during refresh. It recovered after two forced dry-run Host exits, one while minimized and one with a modal confirmation over Settings, and retired the replacement before the window closed. [Active WPF workload](https://github.com/zariouh/drivebench/actions/runs/47671753656/job/146154135984)

A separate extracted-package interaction check used the real WPF actions to Stop and Start, copied the real pairing URI through the clipboard and cancelled it, and opened and dismissed the native Windows diagnostic Save dialog with no phone connected. The hosted desktop did not complete the Save interaction. This leaves full interactive diagnostic ZIP export after a failed exchange or disconnect unverified. A separate exact-package failure test placed a file where Receiver would create its recording directory. The attempted start displayed the failure, and the original process and listener remained active. [Recording destination failure test](https://github.com/zariouh/drivebench/actions/runs/47672243835/job/146153818068) [Packaged action verification](https://github.com/zariouh/drivebench/actions/runs/47671988994/job/146152997221)

## Warmed idle resources

The same Windows runner measured both extracted ordinary launchers twice in alternating order. Each sample used a 12-second settle and 25-second measurement. This was idle without an attached phone or controller Host. CPU time was below process-counter resolution in all four measurement windows.

| Measure | Published 0.3.44 | Candidate 0.3.45 |
| --- | ---: | ---: |
| Launch to visible window | 624–935 ms | 688–760 ms |
| Working set after warm-up | 92.74–92.82 MB | 93.98–94.13 MB |
| Open handles at the end of the sample | 493–494 | 496–498 |
| Threads at the end of the sample | 16–17 | 16–17 |

Handles declined by two to four during all four samples. Warmed 0.3.45 used about 1.2–1.4 MB more working set in these samples. Short startup and idle measurements on a hosted desktop do not establish long-session CPU or device battery effects. [Warmed idle samples](https://github.com/zariouh/drivebench/actions/runs/47671988994/job/146152997186)

## Paired active WPF comparison

On one Windows runner, two independent runs per build used the published 0.3.44 and the 0.3.45 high-contrast revision `12ffdb91b588899d1496882e156bdd3c9554f0a7` before the short-work-area visual correction, each build's packaged Host, authenticated UDP, native named pipes and the same synthetic input peer. Each comparable active window lasted about 12 seconds. The candidate also spent six seconds refreshing the adapter view. Counts below are ranges across the two launches per build. Managed allocation and CPU include the test phone in the same process. [Native paired workflow](https://github.com/zariouh/drivebench/actions/runs/47669852447) · [Per-trial samples and compact histograms](https://github.com/zariouh/drivebench/tree/evidence/receiver-045-native-paired-47669852447/verification/receiver-design-045/paired-native-wpf)

| WPF scenario | Layout updates 0.3.44 → 0.3.45 | Working set 0.3.44 → 0.3.45 | CPU time 0.3.44 → 0.3.45 | Managed allocation 0.3.44 → 0.3.45 |
| --- | --- | --- | --- | --- |
| Active status | 1 → 1 | 107.58–107.59 → 107.28–108.18 MB | 0 → 0 ms at counter resolution | 1.30–1.38 → 1.30–1.35 MB |
| Minimized | 0 → 0 | 108.97–109.01 → 107.75–108.74 MB | 0–31.2 → 0–31.2 ms | 1.25–1.33 → 1.24–1.27 MB |
| Check controls | 2 → 1 | 108.87–109.46 → 109.37–110.50 MB | 0 → 0–31.2 ms | 1.34–1.36 → 1.50–1.52 MB |
| Repeated navigation and theme changes | 9 → 9–10 | 120.72–121.27 → 122.46–123.47 MB | 125.0–140.6 → 156.2–171.9 ms | 11.88–11.92 → 12.83–12.94 MB |

Active and minimized handle counts stayed in the 788–797 range, with 30–32 threads. The candidate's focused preview performed one layout, versus two in the older expanded view, while adding about 0.16 MB of managed allocation in a 12-second sample. Repeated theme changes also added about 1 MB of managed allocation during the scripted burst. These are measured UI costs. Both builds kept their movement authority in all common scenarios, and the new connection page did not replace the active listener. There were zero UDP socket-read intervals of at least 20 ms across 5,788 reference and 6,511 candidate intervals. Queue P99 was 0.1–0.25 ms in both. Admission and both timing stages of the Receiver's IPC write were below 0.1 ms at P99 in both. The at-least-10-ms unexpected feedback send-deadline rates were 35.1 and 27.9 per 1,000, respectively. The forced exits intentionally interrupt the first Host's recording before it can export. Candidate and baseline Host timing are covered separately by the matched graceful trials.

### Active WPF Host timing

An additional same-runner paired test ran the 0.3.44 and 0.3.45 native windows twice and used graceful retirement after the measured scenarios. This preserves the active Host's compact history, unlike the separate forced-exit test. The tested candidate was the high-contrast revision `12ffdb91b588899d1496882e156bdd3c9554f0a7`, before the short-work-area pairing refinements. No transport, Host or active-driving change followed this run. [Native Host timing workflow](https://github.com/zariouh/drivebench/actions/runs/47670708454) · [Recorded histograms](https://github.com/zariouh/drivebench/tree/evidence/receiver-045-native-timing-47670708454/verification/receiver-design-045/graceful-native-wpf)

| Measure | Published 0.3.44 | Candidate 0.3.45 |
| --- | ---: | ---: |
| Fresh-update intervals | 5,775 | 6,509 |
| Fresh-update / all-output P99 | 15–20 ms | 15–20 ms |
| Maximum fresh-update / all-output interval | 17.682 ms | 17.760 ms |
| Fresh or all-output intervals ≥20 ms per 1,000 | 0 | 0 |
| Receiver queue, admission, accept-to-write, and pipe duration P99 | <0.1 ms each | <0.1 ms each |
| Frame-to-Host read, eligible-to-selection, dry-run submission and verification P99 | <0.1 ms each | <0.1 ms each |
| Feedback generation-to-worker P99 | <0.1 ms | <0.1 ms |
| Late feedback send deadlines ≥10 ms per 1,000 | 2.46 | 11.46 |

Feedback deadline tails changed in both directions across the two native workloads. The maximum late deadline in the graceful runs was 15.484 ms on the reference and 15.242 ms on the candidate. Generation-to-send includes intentional cadence waiting, measured separately in the histograms. The exercised 60 Hz input intervals and the eventual output submission paths remained in the same ordinary range. Frequency and severity of physical feedback timing outliers require device measurements.

### Earlier timing outlier investigation

One 60-second trial of the previous 0.3.45 revision recorded 35 fresh-update gaps of at least 20 ms in 3,602 intervals, with a 20.378 ms maximum. The same trial had 37 socket-read intervals at that threshold and a 20.276 ms maximum. Admission queue, accept-to-write, pipe write, frame-to-Host read, and eligible-to-selection P99 each remained below 0.1 ms. No measured samples were omitted or overwritten in those lanes. This locates the variation at or before Receiver ingress, without identifying its source. The other 60-second and five-minute candidate trials in that run had zero 20 ms fresh gaps. Earlier iterations and the native WPF graceful run also exercised the same input path without recurring threshold excursions. [Individual dry-run timing files](https://github.com/zariouh/drivebench/tree/evidence/receiver-045-metrics-47669576471/verification/receiver-design-045/windows-metrics)

## Final matched Windows timing

The exact release source completed two 60-second recorded trials, one 300-second recorded trial and one 30-second recording-disabled trial per build. The comparison ran on one Windows runner with alternating short trials, authenticated 60 Hz UDP, real dedicated IPC and the released separate Host in dry-run mode. Both recording-disabled trials stayed armed and produced no compact CSV. The complete histograms include warm-up. [Exact-source comparison job](https://github.com/zariouh/drivebench/actions/runs/47671753656/job/146154135996) · [All per-trial timing and resource files](https://github.com/zariouh/drivebench/tree/evidence/receiver-045-metrics-47671988994/verification/receiver-design-045/windows-metrics)

| Metric across the recorded trials | 0.3.44 | 0.3.45 |
| --- | ---: | ---: |
| Fresh-update intervals | 25,228 | 25,225 |
| Fresh-update and all-output P99 | 15–20 ms | 15–20 ms |
| Longest fresh-update and all-output interval | 18.003 ms | 19.143 ms |
| Fresh or all-output gaps ≥20 ms per 1,000 | 0 | 0 |
| Max Receiver socket-read interval | 17.783 ms | 19.152 ms |
| Receiver queue P99 | 0.10–0.25 ms | 0.10–0.25 ms |
| Max Receiver queue delay | 5.457 ms | 9.864 ms |
| Accept-to-IPC-write and pipe write P99 | <0.1 ms | <0.1 ms |
| Max pipe write | 0.210 ms | 0.443 ms |
| Frame timestamp to Host read P99 across trials | ≤0.25 ms | <0.1 ms |
| Max frame timestamp to Host read | 2.202 ms | 1.568 ms |
| Eligible-to-selection, dry-run submission and verification P99 | <0.1 ms | <0.1 ms |
| Feedback generation-to-worker P99 across trials | ≤0.25 ms | <0.1 ms |
| Late feedback send deadlines ≥10 ms per 1,000 | 21.97 | 22.94 |
| Late feedback send deadlines ≥20 ms | 1 | 1 |
| Feedback coalesced | 0 | 1 |
| Packet-age rejections, queue overflows and automatic recoveries | 0 each | 0 each |

The largest candidate queue delay occurred in the first 60-second trial. Its queue P99 stayed in the same 0.10–0.25 ms bucket in each repeat, and the five-minute candidate maximum was 6.173 ms. Neither build retained a fresh gap of 20 ms or greater. Unexpected feedback deadlines were close in the final matched runs, and the earlier threshold excursion did not recur. These are software measurements with a dry-run output backend. The full controller, Android sensor and game-to-display paths were outside the measured scope.

In the five-minute recorded trials, Receiver managed allocations were 26.82 MB and 26.71 MB, with no observed GC collections in either trial. Receiver and Host cycle counts differed by less than 1% between the five-minute trials. Receiver resource reports include the local synthetic peer. Host handle counts declined from 283 to 281 in both trials, and the final Host retirement took 131.4 ms and 136.5 ms. CPU-time counters for the test processes are coarse at this load. These samples do not establish long-session leak behavior or hardware power consumption.

## Published Windows prerelease

Receiver `0.3.45-preview` and Host `0.3.33-optimized-loop` are published under `windows-receiver-redesign-v0.3.45`. The tag and downloaded metadata identify `babfb4baf0a1090148765f4ce07ed7f8c626e9a3`. The publication job reused the ZIP and captures from the six successful exact-source verification jobs. The downloaded ZIP matched the tested Windows package, all 431 payload-file digests and the expected .NET 10.0.14 runtime configuration. All 68 published PNGs matched the Windows screenshots byte for byte. [Publication job](https://github.com/zariouh/drivebench/actions/runs/47674141259) · [Release page](https://github.com/zariouh/drivebench/releases/tag/windows-receiver-redesign-v0.3.45) · [Independent download verification](release-verification.txt)

| Download | SHA-256 |
| --- | --- |
| [Windows package](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.45/DriveBench-Windows-Receiver-0.3.45-Host-0.3.33-x64.zip) | `99365a107929442c3a702c6bd4c03e1630bc39b7682c67ef68f866c944559402` |
| [Actual Windows WPF screenshots](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.45/DriveBench-Receiver-WPF-Screenshots.zip) | `2444c40a5f04ddb84628f92006d5a80db191b7d6830290a7d74078bf25f892eb` |

Extract the complete ZIP into a separate folder and open its root `DriveBench.exe`. Use the existing Android 0.3.61-phase6 and saved pairing. Review the interface and try an ordinary Direct USB session including touch, gyro, disconnect, reconnect and closure. Real Windows assistive technology, changes between physical monitor DPI settings, live USB/ViGEm gameplay and the native diagnostic Save interaction remain separate checks. [Acceptance checklist](ACCEPTANCE.md)

To roll back, close 0.3.45 and open `DriveBench.exe` from the separately extracted 0.3.44 / 0.3.33 package. Both versions use the same pairing and settings store. [Windows rollback ZIP](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.44/DriveBench-Windows-Receiver-0.3.44-Host-0.3.33-x64.zip)
