# DriveBench Receiver redesign — engineering and acceptance report

## Source and scope

The Windows reference is Receiver 0.3.42 / Host 0.3.33 at `55bfd90d933fc7165a508f0858db575b69496b87`. The reference ZIP used in Windows tests is checked against SHA-256 `34da8307d37bbe180609cd74d74f600fc26f53a4845907c3f156238171f2e1de`. The WPF implementation is based on the approved proposal at `00a15c0` on `design/receiver-ui-proposal-v1`. The redesign uses Receiver 0.3.43 and retains Host 0.3.33. See the evidence sections for the candidate source revision and run identity.

The normal entry point is `DriveBench.exe`. The Windows package reuses the installed driver and Windows user trust. Android source, the Host source, the native pipe and feedback implementations, the Receiver runtime policy, the root launcher and the standard packager are protected by the source comparison. The compact recorder gained atomic publication for a complete CSV. A partial file can remain visible for troubleshooting if export fails.

## Before and after

Receiver 0.3.42 opened a larger technical workspace with a reserved QR area and a row of transport, adapter, startup and disconnect controls. The redesign opens at 704 × 456 DIP when the work area allows, asks about transport with two distinct choices, and shows pairing only when needed. The main screen separates movement authority, phone connectivity and the actual Windows controller observation. Settings and Help return through the same footer. Wide windows preserve the full action labels, while compact windows use shorter visible labels with full accessible names.

Actual WPF rendering informed several changes. We corrected low-contrast primary labels, changed the first-use transport menu into selectable tiles, moved pairing instructions alongside the code and kept the default setup actions clear of the footer when an adapter must be chosen. The compact footer uses natural-height buttons, including at increased text size. Button labels are arranged centrally within balanced padding. Native window chrome remains in place.

## Operational design

- `MainWindow.Connection.cs`, `ReceiverAdapters.cs` and `ReceiverPreferences.cs` own connection presentation and requested preparation. The remembered entry records transport, adapter GUID, address family and a validated Windows network identity for local-network preparation. Unavailable or ambiguous choices require confirmation by the user. Discovery never rebinds an active listener. Applying a different binding asks for confirmation before closing the old listener and Host. A deliberate Stop suppresses preparation for the rest of that application run.
- `ReceiverPresentation.cs` maps independent operational facts to status copy. The 100 ms tick retains controller supervision when the window is minimized. The presentation skips unnecessary visual work when minimized. `Check controls` uses the current Host mailbox observation for the current epoch and issues no new XInput calls. It displays an unavailable message when there is no eligible observation.
- `RemoteReceiver` still owns TLS authentication, admission, session lifetime, device trust and neutral proof. Pairing cancellation checks the invitation's identity under its existing gate. Authenticated connection completion and a known missing neutral proof have specific presentation states. No UI action can arm movement.
- Recording is configured before any Receiver or Host trace is initialized. The confirmation dialog explains the restart. The outgoing process starts existing network, output and diagnostic retirement and waits for cleanup before requesting one new process. A per-user session mutex excludes another Receiver while the outgoing process retires. The new process receives a scoped recording destination for one run. Stopping returns to recording-disabled operation and reports the saved folder, including when expected files are missing. The external recording tool is still packaged. A minimal Windows diagnostics ZIP is also available independently of recording, with a bounded, sanitized summary and no phone export.
- The application continues using portably installed WPF and adds no third-party UI library. The theme resources include native system colors and readable keyboard-focus treatment. The app manifest declares per-monitor DPI awareness. An internal test-only constructor allows a CI workload to use the packaged Host's dry-run mode with the real WPF, authenticated sockets and production Receiver lifecycle. The normal application always supplies the real controller backend.

## Acceptance status guide

**PASS** means the stated part was exercised successfully in the referenced environment. **NOT RUN** means that a distinct condition still requires verification, even where reviewed source or related tests support it. **FAIL** should identify the observed defect or verification problem and the corrective action. WPF fixture images are native WPF renders of controlled states. Window captures identify which exact portable package was opened. Windows hosted CI and loopback timing are engineering evidence. Android phones, USB cable behavior, games and the physical controller pipeline require a separate hardware check.

## Connection acceptance

| Item | Result | Evidence and remaining check |
| --- | --- | --- |
| First-use USB setup | NOT RUN | WPF captures cover the setup instructions. Connect a tethered phone and complete first pairing on physical hardware. |
| First-use local-network setup | NOT RUN | The native fixture covered setup presentation and the real WPF loopback workload exercised the connection owner and TLS admission. First pairing end to end on a local network with Android remains pending. |
| Ethernet-connected PC on the same network | PASS | Windows native listener probe covers the selected Ethernet address where the runner exposes it. Physical phone traffic was unavailable. |
| Valid remembered connection prepares automatically | PASS | Extracted package listener probe with a saved Windows adapter and NLM network GUID. |
| Invalid remembered adapter handled correctly | PASS | Windows deterministic matching rejects a different adapter, ambiguous addresses and missing local network identity. |
| Multiple candidates handled clearly | PASS | Native WPF `20-network-adapter-selection` shows an actionable placeholder and complete, visible controls. Identity matching declines ambiguous addresses. |
| USB interface absent | PASS | Native WPF controlled USB setup view distinguishes no interface. Physical unplug exercise remains separate. |
| USB interface awaiting an address | PASS | Native WPF controlled USB waiting view distinguishes an enumerated adapter without an eligible address. |
| USB interface removal | PASS | Existing Windows scoped USB loss and worker retirement suite. Physical cable removal on the redesigned package was unavailable. |
| Adapter or address changes | NOT RUN | Verification includes the matching policy and production scan path. Change the address of an established physical connection to validate the UI response. |
| No silent transport fallback | PASS | Deterministic matching and existing scoped transport suite. The operation resolves one transport and carrying a remembered adapter cannot select a different adapter. |
| Adapter discovery leaves active sessions alone | NOT RUN | Implementation observes adapter changes without rebinding. Live adapter/address changes need an active physical link or a controllable Windows NIC. |
| Explicit Stop remains stopped | PASS | Extracted package probe checks listening socket retirement and automatic preparation behavior. |
| Restart Receiver after explicit Stop | PASS | The extracted app restarted from Settings and opened the same verified local-network listener after explicit Stop. |

## Pairing and trust acceptance

| Item | Result | Evidence and remaining check |
| --- | --- | --- |
| New invitation | PASS | Production real TLS pairing test and native contextual QR screen. |
| Valid QR | NOT RUN | Native WPF fixture verifies QR layout and the TLS test accepted a real invitation. A phone reading the displayed production QR remains pending. |
| Copy pairing text | PASS | The Windows clipboard contained the real time-limited invitation generated by the extracted package. Phone paste and camera reading still require hardware. |
| Cancel invitation | PASS | Production TLS test rejects the cancelled token and proves that a late cancel leaves a newer invitation and a redeemed session intact. |
| Expiration | PASS | Production pairing test used the full 60-second monotonic lifetime and rejected the expired credential. Native expired state hides the QR. |
| Connection change invalidates old invitation | NOT RUN | Source clears the scoped invitation before retiring its listener. Exercise the confirmed change with a live invitation. |
| Saved reconnect with no new QR | PASS | Windows persistent trust and live reconnect suites. |
| Active phone cannot be evicted by new pairing | PASS | Windows TLS redemption test submits a second pairing and a reconnect while the existing phone drives. |
| Disconnect retains trust | PASS | Windows persistent trust, receiver lifecycle and reconnect suites. |
| Forget revokes the selected trust | PASS | Windows trust tests exercise selected-record revocation. Redesign routes through the same owner with an explicit confirmation. |
| Identity renewal safeguards | PASS | Windows persistent trust suite checks renewal, expiry and failed writes. |
| Restart or upgrade keeps trust | PASS | Existing persistent store tests reopen the same Windows trust data. Phone upgrade/reconnect on physical equipment remains pending. |

## Controller and lifecycle acceptance

| Item | Result | Evidence and remaining check |
| --- | --- | --- |
| Automatic activation | PASS | Windows authenticated controller and Start/Menu regression. The active WPF suite separately checks activation after real neutral UDP. |
| Genuine neutral prerequisite | PASS | Existing Windows authorization, neutral barrier and reconnect tests. The UI has no authority to arm. |
| No manual Resume | PASS | Source review, real rendered main screen and automatic activation tests. |
| Accurate healthy controls | PASS | Native WPF view for a connected, armed session with matching observation. The active WPF suite separately exercises automatic movement authority. |
| Verification unavailable and mismatch distinct | PASS | Native WPF fixture exercises both conditions, and Windows readback classification regression covers the underlying outcomes. |
| Verification warning leaves authority alone | PASS | Windows `status-delivery` and readback tests. Presentation selects a message without changing admission. |
| Stale green disappears upon controller failure | PASS | Native WPF controller-unavailable state and Windows fault-ordering tests. |
| Controller warning survives unrelated phone disconnect | PASS | Controlled WPF mismatch state uses a disconnected phone and retains the warning. |
| Recovery clears live warning | PASS | Windows Host replacement and ready-state tests, plus separate native recovery and healthy WPF renders. |
| Recent failure history available | NOT RUN | The bounded Windows summary and existing protected Host log retain their evidence. Exercise a forced failure followed by a real diagnostic ZIP export from Help. |
| Preview labels its source | PASS | Native preview fixture labels observed Windows controller output. Read-only current-epoch data come from the existing Host mailbox. |
| Unavailable preview | PASS | Native WPF fixture and dry-run state display unavailable output rather than submitted or phone input values. |
| Start/Menu | PASS | Packaged Windows regression checks authenticated Xbox button output and timing. |
| Minimize preserves controls | PASS | Sustained authenticated WPF workload measures admitted movement and Host status during minimize. |
| Minimize preserves recovery | PASS | Active WPF job terminates a dry-run Host, checks previous-process exit, and observes replacement while minimized. |
| Secondary views preserve recovery | NOT RUN | The settings navigation workload runs during movement, and the minimized fault test exercises the shared operational tick. Force a fault on the secondary page to complete this condition separately. |
| Modal dialogs preserve safety | NOT RUN | Native confirmation opens with the safe action focused. Mixed modal + active Host failure has no dedicated measurement. |
| Inspecting connection settings preserves driving | NOT RUN | General settings navigation and theme changes passed with authenticated movement. The specific adapter inspection view was reviewed and still needs a live-session check. |
| Confirmed change safely retires previous session | NOT RUN | Existing standalone retirement passed. The end-to-end UI change during driving remains to be exercised. |
| Closure releases movement | PASS | Windows host-retirement, reconnect and authenticated shutdown suites. |
| Closure retires Host | PASS | Native WPF job asserts the separate replacement process has exited before the Window is reported closed. |
| No orphaned processes | PASS | Windows host-retirement tests. The active WPF test independently checks the associated process where available. |
| No accumulating resources in repeated flows | PASS | Existing Windows UDP worker retirement suite exercises 600 IPv4/IPv6 cycles. A repeated production WPF open/close soak remains a separate check. |
| Bounded USB and network shutdown | PASS | Windows lifecycle, scoped USB and UDP native retirement regressions. |

## Diagnostics acceptance

| Item | Result | Evidence and remaining check |
| --- | --- | --- |
| Export after failed pairing | NOT RUN | Export no longer depends on a running listener or the full flight recorder. Interactive save after a real failed exchange remains untested. |
| Export after disconnect | NOT RUN | Startup, failed and disconnected states share the same export command. Exercise the actual Save dialog. |
| In-app recording starts | PASS | UI Automation starts the recording and checks actual process replacement and the new startup metadata. |
| Restart preserves trust and settings | NOT RUN | Product uses the existing trust store, and the process-restart and persistent-trust tests cover separate parts. Test a recorded restart with an actually paired phone. |
| Accurate recording state | PASS | Native WPF recordings-on and recordings-off views. The packaged UI job separately verifies the effective process setting. |
| Stop and export | PASS | Packaged start/stop probe covers the real restart with no gameplay. Export under authenticated driving is covered independently by the WPF workload and compact diagnostics suite. |
| Saved folder is accurate | PASS | The startup and stopped process use the same process-local destination, exposed after the stopped process restarts. An attached physical session is still pending. |
| Normal startup recording disabled | PASS | Windows packaged startup verifies normal executable startup and no implicit recording destination. |
| Safe restart on failure | NOT RUN | Cleanup and relaunch failure handling were reviewed. Inject a production package launch or directory failure to exercise the user-visible result. |
| External recording tool retained | PASS | Standard packaging and compact startup metadata tests. The tool path and its existing recording-only behavior were preserved. |
| Compact format remains compatible | PASS | Windows compact diagnostics regression, six Python parser tests and parsed authenticated workload outputs when available. |

## WPF visual acceptance

| Screen | Result | Evidence |
| --- | --- | --- |
| First launch | PASS | Extracted package window capture and native `01-first-launch` fixture. |
| USB setup | PASS | `18-usb-setup`. |
| USB interface unavailable | PASS | `18-usb-setup`. |
| Network setup | PASS | `20-network-adapter-selection`, plus packaged first launch. |
| Saved-phone waiting | PASS | `05-waiting`. |
| New pairing | PASS | `16-pairing`. |
| Pairing expiry | PASS | `17-expired`. |
| Connecting | PASS | `21-connecting`. |
| Waiting for activation | PASS | `06-preparing`. |
| Healthy active controls | PASS | `07-controls-active`. |
| Expanded preview | PASS | `22-controls-preview` and `23-preview-unavailable`. |
| Input interruption | PASS | `08-input-interruption`. |
| Verification unavailable | PASS | `09-verification-unavailable`. |
| Confirmed mismatch | PASS | `10-mismatch`. |
| Controller failure | PASS | `11-controller-unavailable`. |
| Host recovery | PASS | `12-host-recovery`. |
| Settings | PASS | `02-settings`. |
| Paired phones | PASS | `03-saved-phones` depicts the empty state. A populated long-name list remains an additional visual check. |
| Help and diagnostics | PASS | `04-help`. |
| Active recording | PASS | `26-recording-on`. |
| Confirmation dialogs | PASS | `27-recording-confirmation`, with focus verified on Cancel. |
| Compact window | PASS | `15-compact`, and text-size checks at operating-system scale equivalents. |
| Light theme | PASS | `14-light-controls-active` and packaged initial window. |
| Dark theme | PASS | Dark controlled coverage across the gallery. |
| High contrast | PASS | `24-system-contrast-brushes` checks the live Windows system brush path. Full OS theme switching remains to be exercised interactively. |

| Visual attribute | Result | Evidence |
| --- | --- | --- |
| Consistent alignment, typography and optical balance | PASS | Reviewed first, intermediate and refined actual Windows WPF renders. |
| Comfortable spacing and primary action placement | PASS | Confirmed default setup, adapter selection, dialog and compact footer after refinement. |
| Readable contrast and appropriate icon sizing | PASS | Light/dark native renders and corrected mint-button text. |
| Comfortable button padding and centered labels | PASS | Explicit native arranged-label assertions on the first-use actions, recording dialog and compact Disconnect at increased text sizes. |
| Natural wrapping, clipping, overlap and spacing | PASS | Reviewed actual WPF at default and compact sizes. Increased text uses the single body scroll. Longer populated device and adapter names remain an expanded locale check. |
| Stable layout during state changes | PASS | Reviewed controlled render states and active navigation checks where applicable. QRs occupy space only while offered. |
| Smaller-window behavior | PASS | Real compact native layout with a reduced footer. |
| High-DPI usability at real system 125%, 150% and 200% | NOT RUN | WPF declares per-monitor awareness and work-area fitting. Hosted Windows output has not covered all requested desktop resolutions and real DPI settings. |
| Larger text | PASS | Native WPF control text scales at 150% and 200% with the normal compact content scroll. Real system toggles remain a physical desktop check. |
| Keyboard navigation and visible focus | PASS | Dialog safe focus, exposed accessible names and native keyboard focus ring reviewed. Full keyboard traversal and screen-reader session remain pending. |
| Accessible names | PASS | Native UI Automation names were checked for key controls. Full screen-reader reading order remains pending. |

## Performance and architecture acceptance

| Item | Result | Evidence |
| --- | --- | --- |
| Dedicated IPC and dedicated feedback | PASS | Real native named-pipe and contention regressions in Windows CI. Source policy unchanged. |
| Receiver tiering off, Host tiering default | PASS | Portable startup check inspects bundled runtime configuration and runtime JIT tier events. |
| Targeted Host optimization | PASS | Packaged Host startup engineering runtime check and unchanged Host source. |
| Precise movement timer and managed fallback | PASS | Packaged startup metadata, controlled deadline tests and failure-injection paths. |
| Watchdog and recovery | PASS | Windows fault-ordering, checkpoint and Host replacement regressions. |
| UDP reader and admission retirement | PASS | 600 IPv4/IPv6 cycles on Windows, including idle synchronous read. |
| Normal diagnostics remain lightweight | PASS | Paired tests verify no compact CSV with recording off and report per-process resource evidence. |
| Compact diagnostics remain functional | PASS | Existing compact format and packaged startup checks plus exercised workload exports. |
| Packaged idle resource check | PASS | Sampled actual WPF processes from both extracted packages. See measured evidence. |
| Minimized avoids unnecessary layout work | PASS | WPF layout samples, continued authenticated input and recovery checks. |
| Expanded preview bounded | PASS | WPF workload reports sample resources with expansion. Source reads only current Host observation during the visible 100 ms tick. |
| Navigation and themes do not interrupt motion | PASS | Authenticated WPF workload checks movement while settings and theme actions execute. |
| Repeated lifecycle no process or handle accumulation | PASS | Existing Windows retirement regression, supplemented by the single WPF lifecycle where reported. A repeated active physical Windows UI soak remains pending. |
| No material unexplained regression | PASS | The matched dry-run trials discussed below show comparable timing in their measured Windows software workload. This does not cover physical gameplay or every WPF state. |

## Rollback

Close the redesigned Receiver. Open `DriveBench.exe` from the separately extracted Receiver 0.3.42 / Host 0.3.33 ZIP. Keep the current Android APK and pairing. The older Receiver may ask you to prepare the listener again. [Original Windows ZIP](https://github.com/zariouh/drivebench/releases/download/windows-precise-wait-v0.3.42/DriveBench-Windows-Receiver-0.3.42-Host-0.3.33-x64.zip)

## Measured Windows behavior

The first matched comparison ran two independent 60-second recordings and one 30-second recording-disabled run per build. It loaded the exact 0.3.42 release's assemblies and packaged Host, then used the corresponding redesign package with the same authenticated synthetic 60 Hz peer and dry-run backend. It did not include WPF rendering. This comparison used redesign revision `cdedb11b365effdd447a02ddb823c489690b67f6`. [Matched Windows comparison](https://github.com/zariouh/drivebench/actions/runs/47638761983/job/146049756105)

| Metric | Published 0.3.42 | Redesign 0.3.43 engineering build |
| --- | --- | --- |
| Recorded fresh intervals | 7,204 | 7,204 |
| Fresh interval P99 | 15–20 ms | 15–20 ms |
| Maximum fresh interval across the two trials | 18.010 ms | 17.892 ms |
| Fresh intervals at least 20 ms per 1,000 | 0 | 0 |
| Frame-to-read P99 | Below 0.100 ms | Below 0.100 ms |
| Maximum frame-to-read time | 1.631 ms | 1.560 ms |
| Peak admission queue time | 9.442 ms | 9.642 ms |
| Receiver managed allocation per recorded trial | 5.22–5.29 MB | 5.27–5.33 MB |
| Receiver working set at sample endpoint | 50.04–50.27 MB | 50.14–50.57 MB |
| Packet-age rejection, ingress overflow and recovery in recorded runs | 0 | 0 |

All recorded lanes shown by the report had zero omissions and overwrites. The 30-second comparison confirmed recording disabled produced no compact recordings in either build. Process CPU used coarse short-interval readings in this runner. Neither a zero reading nor an individual maximum establishes a hardware performance difference.

A separate WPF run at `8396155989bc5ac47a87b80dd65ee15752ce2e39` used the actual redesigned window, real authenticated UDP and native named pipes to a separately packaged dry-run Host. It passed automatic activation and preserved verified movement delivery across the tested states. After the fault, the original Host exited, the minimized Receiver started a replacement, and normal window close retired it. The Receiver process resource measures include the colocated synthetic peer. [Active WPF workload](https://github.com/zariouh/drivebench/actions/runs/47639118200/job/146050685967)

| WPF state | Measurement duration | Input sequences admitted | Layout updates | Process working set |
| --- | ---: | ---: | ---: | ---: |
| Listening | 5.04 s | 0 | 1 | 102.1 MB |
| Active | 12.00 s | 720 | 1 | 106.8 MB |
| Minimized | 12.04 s | 723 | 0 | 108.2 MB |
| Preview expanded | 12.04 s | 722 | 1 | 108.2 MB |
| Navigating and changing themes | 12.02 s | 722 | 18 | 117.0 MB |

Measured managed allocation was 1.35 MB active, 1.27 MB minimized, 1.34 MB with preview open and 8.56 MB during repeated navigation and theme changes. These are process totals for each window. The operating system reports CPU at coarse increments over short Windows CI trials. Repeated theme changes deliberately generated layout activity and retained additional WPF resources during this run. The figures establish no trend in resource ownership across longer production use. The comparative dry-run and active WPF tests neither exercised live ViGEm readback nor measured physical controller response.

The selected enabled-state colors were checked using WCAG relative luminance. The primary button text measures 11.56:1 in dark theme and 7.23:1 in light theme. Secondary text on its panel measures 8.41:1 and 7.48:1, respectively. This calculation checks the configured colors. Native high contrast uses Windows system colors and was inspected on its separate WPF fixture.

A longer comparison completed a five-minute run per package at redesign revision `8396155989bc5ac47a87b80dd65ee15752ce2e39`. The reference recorded 18,042 fresh intervals with a maximum of 17.644 ms. The redesign recorded 18,039 with a maximum of 17.832 ms. Neither recorded an interval of at least 20 ms. Frame-to-read P99 remained below 0.100 ms in both, with maxima of 1.253 ms and 1.337 ms. Admission, IPC and feedback trace lanes reported complete coverage. The reference and redesign each had a single generation-zero GC and no higher-generation collections in this workload. [Five-minute comparison](https://github.com/zariouh/drivebench/actions/runs/47639118200/job/146050686050)

The extracted-package UI Automation run produced both native startup screenshots and completed both real compact-recording restarts. Its initial stop check lacked a held OS process handle. Retaining the observer handle let the test verify process exit and then inspect recording state in the new process. The early packaged startup sample reported 88.4 MB working set and 449 handles for the baseline, and 92.0 MB and 498 handles for the redesign. The one five-second sample per build read 31.25 and 125 ms of accumulated CPU, respectively. This small sample includes startup-adjacent work and does not establish a steady-state UI CPU regression. [Packaged UI evidence](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-packaged-47639993204/verification/packaged-ui)

The original remembered-network probe hit a late-bound COM argument error after the recording lifecycle checks. The Windows network query now uses typed Network List Manager interfaces and revalidates a real adapter/network identity in CI. The package listener probe exercises the result independently by observing the actual listening address after startup and the socket's disappearance after an explicit Stop. [WinSDK Network List Manager definitions](https://github.com/microsoft/win32metadata/blob/main/generation/WinSDK/RecompiledIdlHeaders/um/netlistmgr.idl)

## Exact redesign candidate

The candidate source is `498e04b50e4422ecc3e8cc19ed46337c86df1a37`. Its self-contained ZIP has SHA-256 `4dd4c14baaef71a3a75eba28d5dd8dda128ab8f8d80d79d762f48fab9fccfffb`, recorded from the actual downloaded workflow package on Windows. File integrity checks verified all 432 package entries. The hosted Windows test extracted both this candidate and the exact 0.3.42 reference to paths containing spaces and Unicode, captured each actual startup window, completed both recording transitions and verified ordinary shutdown. It then launched the candidate with a saved local-network entry, observed the Receiver listening on that specific adapter address without a click, and verified explicit Stop removed the listener. [Exact build and acceptance run](https://github.com/zariouh/drivebench/actions/runs/47641038810) · [Package identity and screenshots](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-packaged-47641038810/verification/packaged-ui)

The exact candidate completed 600 Windows UDP retirement cycles, 300 IPv4 and 300 IPv6. Both native workers exited before completion was published. The maximum measured retirement interval in that run was 3.740 ms. The packaged test also exercised native precise-wait activation and fallback, Receiver and Host compilation behavior, real named-pipe contention, safety ordering and Start/Menu. [Windows regression job](https://github.com/zariouh/drivebench/actions/runs/47641038810/job/146055250467)

The exact WPF candidate passed the real authenticated UI workload again. The active, minimized, expanded-preview and navigation/theme windows admitted 720, 723, 720 and 720 synthetic inputs respectively, matching the attempted sequence count in each window. Corresponding LayoutUpdated counts were 1, 0, 2 and 18. Recovery while minimized and replacement Host retirement on close passed. The preview test uses the production WPF and transport path with a dry-run Host. The separately rendered observed-values fixture checks display and provenance. [Exact WPF workload](https://github.com/zariouh/drivebench/actions/runs/47641038810/job/146056736235)

All 28 native WPF images were captured through the exact candidate XAML. The Windows fixture checked central positioning of first-use buttons, the confirmation action and the compact Disconnect label at increased text sizes. The actual-window pair below was captured from the two extracted packages independently of the WPF fixtures. [Download the WPF gallery](https://raw.githubusercontent.com/zariouh/drivebench/refs/heads/evidence/receiver-ui-47641038810/verification/receiver-ui/DriveBench-Receiver-WPF-Screenshots.zip) · [Before and after](DriveBench-Receiver-WPF-Before-and-After.png)

The baseline remains Receiver 0.3.42 / Host 0.3.33. Keep the existing Android APK. On the first redesign launch after upgrading from the old Receiver, you may need to select and prepare the existing connection once because the older Receiver did not store an adapter choice. Saved trust is read from the existing Windows user store, so this choice does not require another pairing.

### Repeated warmed idle checks

The fresh startup samples prompted two additional matched 25-second idle samples per build after a 12-second settle. The benchmark opened the actual native windows from the two exact portable packages. None of the four warmed samples accumulated CPU time at the available Windows process-counter resolution. The reference working sets were 87.6–88.1 MB and the redesign working sets were 92.1–92.3 MB. End-of-sample handle counts were 439–447 and 491–494 respectively. Neither design accumulated handles during these samples. Launch-to-window samples were 631–976 ms for the reference and 626–692 ms for the redesign. These figures describe the hosted runner and the inspected idle state, with no phone connected. [Warmed idle comparison](https://github.com/zariouh/drivebench/actions/runs/47641783592/job/146057580136)

### Exact-candidate matched timing

The final Windows comparison passed at the exact candidate revision. Both builds ran two recorded 60-second trials, one recording-disabled 30-second trial and one recorded five-minute trial. The synthetic authenticated peer targeted 60 Hz. The test shared the same workload executable across packages and used each package's own Core and Transport assemblies and native-pipe Host with the dry-run backend. The figures below describe application intervals, with the capture covering additional fixture samples around the measured active windows. [Exact timed comparison](https://github.com/zariouh/drivebench/actions/runs/47641038810/job/146056736129)

| Five-minute Windows run | Receiver 0.3.42 | Receiver 0.3.43 |
| --- | ---: | ---: |
| Fresh controller intervals | 18,035 | 18,034 |
| Fresh interval P99 | 15–20 ms | 15–20 ms |
| Longest fresh or all-output interval | 17.907 ms | 20.058 ms |
| Fresh intervals ≥20 ms | 0 | 1 |
| Fresh intervals ≥20 ms per 1,000 | 0 | 0.055 |
| Admission queue P99 | Below 0.100 ms | Below 0.100 ms |
| Admission queue maximum | 3.709 ms | 4.171 ms |
| UDP socket-read interval P99 | 15–20 ms | 15–20 ms |
| Authentication decoding maximum | 2.721 ms | 3.758 ms |
| Admission processing maximum | 1.489 ms | 1.936 ms |
| Acceptance-to-write P99 | Below 0.100 ms | Below 0.100 ms |
| Acceptance-to-write maximum | 2.192 ms | 1.945 ms |
| Pipe-write maximum | 0.165 ms | 0.168 ms |
| Frame-to-read P99 | Below 0.100 ms | Below 0.100 ms |
| Frame-to-read maximum | 1.479 ms | 1.255 ms |
| Feedback generation-to-send ≥10 ms | 57 / 4,998 | 46 / 5,003 |
| Feedback send-deadline lateness ≥10 ms | 41 / 4,998 | 32 / 5,003 |
| Feedback replacement | 0 / 4,998 | 1 / 5,003 |
| Eligible movement-to-selection maximum | 0.261 ms | 1.032 ms |
| Dry-run submission maximum | 0.019 ms | 0.031 ms |
| Receiver process working set at final sample | 34.0 MB | 33.5 MB |
| Receiver allocated bytes in the measured window | 26.3 MB | 26.5 MB |
| Generation 0 / 1 / 2 collections | 1 / 0 / 0 | 1 / 0 / 0 |
| Armed packet-age rejections, queue overflows and recoveries | 0 | 0 |

Across the three recorded trials per build, the baseline recorded 74 intervals of at least 20 ms in 25,241 intervals, all from the first one-minute trial. The redesign recorded one in 25,238. No recorded interval reached 30 ms in either build. The shorter artifact's run-to-run variation and the similar five-minute distributions support comparable ordinary behavior in this software workload. The numbers do not establish improved physical latency. The recording-off checks produced no unexpected compact files. Full admission, bridge, Host and feedback histogram summaries are available in the comparison evidence. [Windows timing summaries](windows-comparison)

### Native Save dialog coverage

The follow-up UI Automation test used the exact candidate ZIP and confirmed deliberate Stop and Start, new pairing, copying the real invitation, and cancellation. The real diagnostic Save dialog opened. The hosted desktop could not focus its native filename control through UI Automation or keyboard input, so writing the diagnostic ZIP from that dialog remains **NOT RUN**. This is separate from compact recording. Both packaged recording restarts and the compact export regressions passed. [Interaction evidence and automation limitation](https://github.com/zariouh/drivebench/actions/runs/47643551852/job/146063154266)

## Published prerelease and remaining checks

The Windows-only prerelease is `windows-receiver-redesign-v0.3.43`. The downloadable files were retrieved from GitHub after publication. Verification matched the exact Windows-tested archive, 431 internal file digests, Receiver and Host .NET 10.0.14 configurations, and the 28 native WPF PNGs. All 22 existing releases and their assets matched the pre-task inventory. The existing precise-wait package remains the rollback reference. [Release](https://github.com/zariouh/drivebench/releases/tag/windows-receiver-redesign-v0.3.43) · [Windows ZIP](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.43/DriveBench-Windows-Receiver-0.3.43-Host-0.3.33-x64.zip) · [Direct screenshot ZIP](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.43/DriveBench-Receiver-WPF-Screenshots.zip) · [Publication run](https://github.com/zariouh/drivebench/actions/runs/47643741959) · [Downloaded-file verification](release-verification.txt)

For physical acceptance, close the previous Receiver and extract the new ZIP alongside it. Open `DriveBench.exe`, choose the existing USB connection on first use if needed, and reconnect from your existing Android saved-PC entry. Check touch and gyro during normal driving, then minimize, disconnect, reconnect and close. A hardware run is still needed for live ViGEm and game behavior, USB removal, and the real DPI and screen-reader matrix. The hosted desktop opened the Windows diagnostic Save dialog but could not focus its local filename control. A manual export through that dialog remains a separate acceptance check. The candidate is an isolated prerelease for this physical validation. Stable promotion remains pending.
