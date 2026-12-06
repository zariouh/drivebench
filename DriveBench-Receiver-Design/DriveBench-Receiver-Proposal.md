# DriveBench Receiver
## Windows interface redesign proposal

**Investigation and design for review** · December 2026

The Receiver should answer one question immediately: **Can I use my phone to control the game?** The recommended design gives the answer a headline, keeps phone connectivity and controller verification visible as separate facts, and places the next action beside the state that needs it. The default window is **704 × 456 device-independent pixels**. Setup, reconnection and driving use the same window. Settings and Help & diagnostics open within it.

[Open the offline prototype](DriveBench-Receiver-Prototype.html) · [Browse all mockups](gallery.html)

![Proposed first launch with Wi-Fi and direct USB choices. Device names and states are illustrative.](mockups/01-first-launch.png)

### Comparison summary

| Decision | Recommendation |
| --- | --- |
| Default and minimum | 704 × 456 DIP default, 424 × 380 DIP minimum, 424 × 420 DIP compact mockup |
| Navigation | Connection home with Settings and Help & diagnostics as secondary views. Back returns to the current session state. Use dialogs for confirmations and short assistance. |
| Primary structure | Current state and immediate action, transport or two status rows, then secondary utilities. The QR replaces the setup body while an invitation is open. |
| Connection | Use the selected transport and offer pairing when needed. With saved phones, wait for the phone to select this PC. Default to one unambiguous eligible adapter and offer an explicit choice when automatic selection is uncertain. |
| Controller status | Say Ready to drive once the active input state and real-controller verification support it. Keep connectivity, output readiness, neutralization and verification independently legible. |
| Diagnostics | Off by default. Keep the existing compact recorder and add an explicit opt-in restart workflow in a later increment. Separate connection summary, logs and engineering metadata. |
| Visual identity | Graphite and green-tinted surfaces, mint for primary actions and positive state, amber for a waiting or recoverable condition, muted red for a blocking problem. Segoe UI Variable or Windows fallback. |
| Complexity | Medium for the WPF redesign. Higher for typed failure events, safe invitation cancellation, offline trust management and recording relaunch. |
| Primary strengths | Faster state comprehension, fewer setup decisions in the ordinary path, less persistent technical material, predictable single-window navigation. |
| Main compromises | Advanced tasks move one level deeper. Ambiguous adapters still require a choice. The conservative recording workflow interrupts the session and asks for confirmation. |

## A. Existing interface audit

### Scope and evidence

I inspected the latest relevant published snapshot, **`55bfd90d933fc7165a508f0858db575b69496b87`**, on `integration/permanent-precise-movement-wait`. It ships Receiver 0.3.42 and Host 0.3.33. The requested integration reference is **`c656f47cc749c4c10afa046c578ea18c75e2c132`**, Receiver 0.3.41 and Host 0.3.32. The Receiver directory differs only in the Receiver project version. The XAML, event handlers and adapter selection are identical. I read both Receiver XAML views, startup, code-behind, the adapter enumerator, pairing and trust paths, output status and automatic recovery, the portable launcher and compact recording lifecycle. [Published snapshot](https://github.com/zariouh/drivebench/tree/55bfd90d933fc7165a508f0858db575b69496b87) · [Requested reference](https://github.com/zariouh/drivebench/tree/c656f47cc749c4c10afa046c578ea18c75e2c132)

This Cloud environment runs Linux. Neither WPF nor the Windows controller driver can be rendered here. The two images labelled **source reconstruction** approximate the authored layout and state from XAML. They are illustrations rather than captures of the running WPF application. Exact Windows native control metrics, keyboard order, narrator behavior and theme rendering still need observation on Windows. The proposed screens are actual Chromium renders of the prototype. All phone, adapter, PC and timing scenario data in the mockups are illustrative. [Receiver XAML](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/MainWindow.xaml) · [Current layout reconstructions](gallery.html#current)

### Findings grounded in source

| Area | Current behavior and implication | Preserve or change |
| --- | --- | --- |
| Frame and hierarchy | The window is 830 × 590 DIP, minimum 680 × 530, with a hard-coded dark surface, large title and persistent setup copy. A fixed 300 DIP QR column and 280 × 280 white square remain when the QR image clears. Only the right body scrolls. The white square can still dominate an active window. | Make the QR conditional. Establish one layout that can reflow below 520 DIP of inner width and scroll vertically through the entire content region. |
| Visual controls | Two native ComboBoxes and a row of Refresh, Start receiver and persistent pink Disconnect. A short local generic button style controls margin and height. The trusted overlay has a separate button style. The app-level XAML declares only StartupUri. No app-wide palette, resource dictionaries, compact layout or icon system was found. | Retain native control semantics, clear focus, explicit action text and contrast. Create shared resources for states and reserve danger styling for actions and conditions that call for it. |
| Starting a connection | At construction transport defaults to Wi-Fi. Source enumerates adapters, selects the first candidate, and exposes the selected IP in the label. Start binds transport and launches controller startup in the same command. Once listening, transport and adapter controls are disabled. | Combine guided transport selection and the ordinary first-pair action at the presentation boundary. Use a manual adapter choice as a meaningful fallback. Keep connection startup and transport replacement gated by the existing lifecycle. |
| Returning users | Saved trust can reconnect without a new QR. The surface still shows first-use instructions. The PC listens and the phone selects the PC. The trusted list is available through Receiver after it starts. No persistent transport preference was found in the inspected Receiver UI code. | Give returning users a dedicated wait state. Add a lightweight preference store and safe summary of existing trust as separate work. |
| QR and clipboard | QR is enabled after listening starts, even while output is starting. An invitation lasts 60 seconds, is consumed for one valid session, and the view clears QR and disables Copy on exit conditions. An expired invitation returns to generic text. | Keep expiry and consumption rules. Show a specific expired state and regeneration action. An explicit cancel must invalidate an invitation server-side before dismissing the UI. |
| Connection and output | The main screen already distinguishes connection, submitted controls and XInput readback. It also exposes per-control values and discovery text at the same level as setup. The wording changes through several status labels, and the UI can display raw exception text. The persistent footer gives Wi-Fi instructions even in USB mode. | Keep distinct facts. Move submitted axes, ports, discovery, raw output errors and build identifiers into details. Elevate the single useful next action. |
| Disconnect and trust | PreviewKeyDown maps Escape to phone disconnect. The trusted-devices panel is an overlay using Visibility. The reviewed code does not establish modal focus trapping or focus restoration for that overlay. Revocation requires disconnection. Identity renewal separately has a native confirmation. Bulk revocation is available. | Escape closes the active panel or dialog. Keep unplug/disconnect explicit. Preserve individual and bulk revocation and identity renewal as separate commands with a consequence statement and safe default. |
| Diagnostics | The persistent Export Diagnostics button is disabled in the minimal build. The full-recorder export is a separate SaveFileDialog and asynchronous ZIP operation. The normal timing tool starts Receiver with a recording directory before any process-local recorder is created. | Show only available support functions. Present compact recording as its own lifecycle operation, with distinct active, saving, saved and failed states. |

[Main window layout and resources](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/MainWindow.xaml#L1) · [Transport start and recovery handlers](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/MainWindow.xaml.cs#L134) · [Adapter discovery and address filtering](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/ReceiverAdapters.cs#L9) · [Pairing, trust and Escape behavior](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/MainWindow.xaml.cs#L287) · [Refresh and status composition](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/MainWindow.xaml.cs#L377)

**Confirmed design exposures** include the permanent blank QR square, the multi-step first-pair sequence, global Escape disconnect, fixed dimensions, an unavailable export action on the main screen and trust access after startup. The assessments of dated visual treatment, visual competition and confusing labels are design judgments. No timed usability study was conducted. Equal state locations, trust constraints, explicit transport, QR expiry, native keyboard semantics, automatic controls and separate verification are worthwhile features of the current design.

## B. Alternatives and selected direction

| Concept | Layout and first-use experience | Advantages | Trade-offs and cost |
| --- | --- | --- | --- |
| **Status-first Receiver · selected** | A single connection surface changes with state. Settings and diagnostics replace the body only when opened. Connection path and output remain visible while driving. | Fast to scan during play. New and returning users see different next actions. Compact size suits a utility left open near the game. | Advanced functions are one level deeper. The status presenter needs explicit priority rules to keep the single view legible. Medium complexity. |
| Guided setup, then a status monitor | Short wizard for transport, pairing and readiness, followed by a separate compact monitor. Device management opens as a dialog. | Best when onboarding needs step-by-step instruction. Each setup task has one clear place. | Wizard state duplicates network and controller state. Recovery and a reconnect can strand a step or send users back through setup. Medium to high complexity and less convenient for experienced users. |
| Navigation rail with Connection, Devices and Diagnostics | Stable sections with persistent navigation. Connection overview can stay on a two-column page with space for details. | Direct access for troubleshooting and managing several phones. Straightforward view composition. | Pays a width cost on every session, encourages permanent dashboard content and gives occasional tools more attention than ordinary driving. Medium complexity, highest UI surface area. |

I selected the first concept because the Receiver owns one active phone session and its most common repeated task is to establish or verify readiness. A persistent rail is more appropriate only if observing several independent devices becomes a regular task. Guided text and QR expiration already provide enough structure for most first pairings. The review rail in the HTML is a scenario picker outside the proposed app chrome.

## C. Connection journeys and status rules

### Setup and reconnection

- **First launch.** Lead with Connect your phone and the two supported paths. The single Pair a phone action starts the selected Receiver path, then opens an invitation once listening succeeds. The controller can start in parallel through the existing path. Surface missing-driver help promptly when confirmed. Pairing can still succeed while output is unavailable. Never present a file's existence as proof of functioning output.
- **Saved phone.** Show the PC name the phone should select. With one saved phone, show its sanitized label. With several, say Waiting for a saved phone and make Saved phones accessible from Settings. Existing protocol requires a phone-initiated reconnect. No additional PC connection button. A saved-phone exercise belongs in onboarding testing because pre-listener knowledge of trust requires a deliberate access design.
- **Wi-Fi / LAN.** A compatible eligible adapter can be selected automatically when unambiguous. If none, prompt to join the local network and offer Check again. With multiple plausible bindings, display readable aliases with the address available in expanded details. Confirm same local network on both devices. Scoped firewall help and guest isolation appear only in help. Retain TCP/TLS, UDP, discovery and pinning behavior.
- **Direct USB.** Use a data cable and enable Android USB tethering. Show Waiting for tethering, then USB tethering detected. Pair or reconnect using USB selected on both devices. Keep link-local scope and stable interface identity behind the scenes. The current USB-loss handler retires its listener, ingress and socket and tells the user to reopen. The proposed inline Reconnect USB action requires an awaited stop-and-rebind coordinator. The initial UI-only release should display Reopen Receiver in this state. A changed address can use a same-identity USB QR to update the saved endpoint. USB must never silently fall back to Wi-Fi.
- **Authentication and invitation failures.** Expired invitation offers Generate a new code. A verified mismatch or outdated record offers a new invitation or help. Authentication checking and detailed failure states require a sanitized, scoped outcome from the existing handshake. Phone names and errors from unauthenticated attempts never become product-level identity. A version mismatch should point to compatible Receiver and Android builds. A wrong transport should say which connection methods should match. No credentials, fingerprints or tokens in the support summary.
- **Disconnect and trust.** Disconnect releases controls and saves pairing. Replace the always-visible red action with an explicit action available during a session, followed by a confirmation with Keep connected as the safe default. For initial release, trust settings can explain that management becomes available after Receiver starts. Longer term, acquire the existing trust store lease safely before showing its read-only summary offline. Keep revocation and identity renewal unavailable during a live session. Individual removal, bulk revocation and renewal have distinct effects, so keep them distinct in UI and command handling.

[Pairing invitation and consumption](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Transport/RemoteReceiver.cs#L273) · [Authentication and negotiation](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Transport/RemoteReceiver.cs#L479) · [USB adapter loss](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Transport/RemoteReceiver.cs#L935) · [Existing phone scanner and paste entry](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/android/app/src/main/java/com/drivebench/controller/ConnectionHub.kt#L354)

### Status-to-action matrix

Use stable presentation states with title, explanation and one next action. A blocked or terminal state takes precedence over the ready headline. Independently update the phone and controller rows. Preserve the first useful failure cause until a new connection or confirmed recovery supersedes it.

| Condition | User-facing headline | Action and evidence rule |
| --- | --- | --- |
| Receiver starts / socket is not listening | Starting connection | Progress with cancellation where safe. The actual listener readiness drives the next step. |
| Listener active / phone absent | Waiting for phone | Present the selected transport and phone instructions. A neutral verified controller can be shown separately as available. |
| Known connection attempt in handshake | Checking pairing | Requires a bounded, scoped handshake event. Keep the phone row disconnected until authentication succeeds. |
| Connected / sync or neutral conditions pending | Preparing controls | Ask for pedals released and steering centered where relevant. Read `ReceiverView.Sync` and the existing grant and neutral status. |
| Connected + armed + real output verified | Ready to drive | Separate Phone connected and Virtual Xbox controller verified facts. The headline covers both movement at rest and active steering. Game controller selection remains a separate task. |
| Armed / verification pending or unavailable | Controls active · verifying controller / Controller verification unavailable | Distinguish permission to drive from XInput confirmation. Do not make a mismatch into a disconnect, and do not change the safety policy in the presenter. |
| Freshness recovery / phone session retained | Controls temporarily released | Explain expected automatic recovery. When neutral output is independently observed, show Neutral in the output row. Until then, use Waiting for controller confirmation. |
| Host-recovery attempt executing | Restoring the controller | Explain that controls stay released. Existing recovery policy owns timing and attempt budget. Never add a second retry scheduler. |
| Recovery exhausted / persistent output mismatch | Controller unavailable / Controller output problem | Offer Retry controller only when permitted, with diagnostic copy. Show lost phone separately if the session was closed. |
| Confirmed missing or incompatible ViGEmBus | Virtual controller unavailable | Direct user to official driver setup. Keep the phone row factual. The presenter should use a stable error code or confirmed readiness probe. |
| Wi-Fi loss / USB removal | Connection lost / USB connection lost | Explain how to restore that transport. Show pairing retained. Recover on the same transport or offer an explicit transport change. |
| Trust identity expired or damaged | Pairing needs attention | Offer renewal only for expiry and only disconnected. If local trust cannot be opened, explain recovery of the original Windows user data. Do not overwrite it or try a new identity silently. |

`ReceiverView` already exposes connection, arm, sync, recovery and sequence facts. `OutputAvailability` distinguishes Ready from CanArm, and `OutputReadback` distinguishes pending, verified, unavailable and persistent mismatch. The active friendly phone name and detailed handshake phases are not fields in that view. The prototype illustrates them as proposed read-only presentation fields after authenticated session assignment. The existing trusted-name sanitizer strips control and format characters and caps length. Use it for phone labels and show a short identifier where duplicate names are ambiguous. No main-screen latency meter is proposed. Feedback timing, input update intervals and application stages are separate measurements. Physical action-to-display latency is outside the available telemetry. [Receiver view and connection reason](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Transport/RemoteReceiver.cs#L393) · [Output status and verification](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Transport/HostConnection.cs#L7) · [Trust storage and display names](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Transport/TrustedDeviceStore.cs#L10)

## D. Visual design system

### Tokens

| Role | Dark | Light |
| --- | --- | --- |
| Window | `#12191D` | `#F4F7F6` |
| Title and footer | `#172126` | `#E8EEEC` |
| Status/pairing surface | `#1B262B` | `#FFFFFF` |
| Secondary control fill | `#223139` | `#EDF3F0` |
| Structural divider | `#34474D` | `#BDCCC7` |
| Interactive outline | `#70848A` | `#65817B` |
| Primary text | `#EDF4F1` | `#182824` |
| Secondary text | `#B3C2C4` | `#405A54` |
| Helper text | `#9AAFB1` | `#4A6560` |
| Primary button / text on it | `#A6EFBD` / `#12291B` | `#226247` / `#FFFFFF` |
| Primary hover / pressed | `#BDF6CE` / `#89DCA7` | `#1B523B` / `#153D2D` |
| Verified/status fill | `#A6EFBD` / `#243B32` | `#205D44` / `#DEEFE3` |
| Waiting or warning/status fill | `#F2CF91` / `#392F22` | `#73501C` / `#FBEFD7` |
| Failure/status fill | `#FFA9A8` / `#402E32` | `#922D2B` / `#F7E3E0` |
| Keyboard focus | `#A1CDFF` | `#125EA8` |
| Disabled foreground | `#8B9A9C` | `#576C66` |

Adopt **Windows default** appearance and provide explicit Light and Dark preferences. The primary mockups use dark to show the visual direction. Light uses the same information hierarchy and semantic states. Windows High Contrast overrides both and maps to native system brushes. All status chips contain text with an optional icon. They supplement the headline and the underlying state rows. Abstract phone-to-controller line art illustrates the selected transport and state in the broad layout. It is static, duplicated facts stay available in text and the art can be hidden to make room at narrow widths.

### Layout and components

- Use **Segoe UI Variable Text/Display** where installed, and Segoe UI otherwise. The prototype uses the platform font stack. Linux captures may use a fallback. Use 28–30 DIP for the primary heading, 24–26 for secondary pages, 14 for body and row titles, 13 for primary action labels and 12 for helper text and status. Keep telemetry code at 12 DIP in Consolas or a system monospace. Keep the title and line spacing legible under Windows text scaling.
- Use a 4 DIP base grid with 8, 12, 16 and 24 DIP steps. Align heading, body rows and actions to the same left edge. Standard window content padding is approximately 24 DIP. Compact content uses 16 DIP. Use 1 DIP dividers, control corners of 6 DIP, panels of 8–10 DIP and native top-level Windows framing with its normal snap and system menu behavior. The prototype draws approximate chrome to communicate scale.
- Use plain text for the primary verb. Ordinary command targets are at least 36 DIP high, primary actions 40 DIP and transport choices about 48–52 DIP. Icon-only utilities should have an accessible name and 32 DIP or greater hit area. Use a single approximately 18 DIP line-icon family. Standard buttons show fill on hover and pressed feedback. Keyboard focus is a visible 2 DIP outline with space around it. Disabled actions explain the prerequisite nearby when the reason is consequential.
- Pairing uses a monochrome QR on white with a four-module quiet zone. Render at integral module sizes using the existing frozen bitmap or a WPF drawing at the selected DPI. Design for 176–192 DIP at default, with a smaller code at compact width only if the physical scan target passes. Offer Copy pairing code as the equivalent route. Announce invitation expiry once. Do not announce each second or regenerate the invitation automatically.
- A single active page uses one main title and descriptive row names. Help actions use plain text. Tooltips describe unfamiliar icons with the same accessible name and no timing claims. Loading uses a stable meaning such as Verifying controller, not an indeterminate promise about connection quality. A dialog states the affected phone or PC and the consequence. Keep safe choices selected first. Avoid using a modal for ordinary recovery.

### Scaling and accessibility

| Display | Logical work area considerations | Recommended behavior |
| --- | --- | --- |
| 1366 × 768 at 100% | 1366 × 768 DIP before taskbar | Open at 704 × 456. Keep setup readable alongside other windows. |
| 1366 × 768 at 125% | About 1093 × 614 DIP before taskbar | Same default should fit without maximizing. Cap height to the reported monitor work area. |
| 1366 × 768 at 150% | About 911 × 512 DIP before taskbar | Default maps to roughly 1056 × 684 pixels. Fit to actual work area and keep header/footer visible. Scroll only the content region if necessary. |
| 1920 × 1080 at 100/125/150% | About 1920 × 1080, 1536 × 864 or 1280 × 720 DIP before taskbar | Start at the same default. Extra width can show wider diagnostics and text without drastically widening the reading measure. |
| Compact or oversized text | 424 × 380 DIP minimum. The compact mockup is 424 × 420 DIP. | Stack choices or drop nonessential illustration in narrow content. Allow vertically scrolling QR help and settings. Keep disconnect, back, focus and important state discoverable by keyboard. |

Keep the WPF keyboard traversal simple: title chrome, current body in reading order, then footer controls. Focus the first useful field or heading on deliberate navigation. Keep focus in place during background state changes. Escape goes back or dismisses the active dialog. When a dialog closes, restore focus to its origin or the next logical action. Use UI Automation names, descriptions, a polite live region for discrete state transitions and a native dialog focus scope. Test large text, Narrator, Accessibility Insights, Windows High Contrast, magnification and movement between displays. Stay within the actual work area rather than relying on screen resolution alone. The prototype's simulated sizing is evidence of layout behavior in Chromium, with native Windows high-DPI and accessibility checks pending.

## E. Mockups and prototype

The visual gallery covers first launch, Wi-Fi pairing, expired code, saved reconnection, USB waiting and detected, preparing, active controls, input interruption, Host recovery, USB removal, unavailable driver, settings, diagnostics, recording confirmation, compact and light. It also includes two approximate reconstructions of the current Receiver for comparison. The HTML prototype runs without a connection to DriveBench. Its side controls simulate events from the phone, driver and connection. They are outside the proposed Receiver window. The QR is a readable sample with no pairing payload. No engineering selector appears in the proposed user interface.

![Ready to drive with separate phone connection and verified controller rows. Illustrative state.](mockups/07-ready-to-drive.png)

![Compact timing diagnostics and support actions. Illustrative state.](mockups/12-diagnostics.png)

[Mockup gallery](gallery.html) · [Interactive prototype](DriveBench-Receiver-Prototype.html)

## F. WPF implementation roadmap

### 1. Pure visual shell and resources · low to medium complexity

Retain native Windows chrome, DPI-aware layout and built-in control semantics. Replace MainWindow's local styles with merged light, dark and high-contrast resource dictionaries. Establish styles for Buttons, choices, TextBlocks, focus visuals, state tags, disclosure rows and modal surfaces. Build small reusable status rows, transport choices, invitation panel and next-action components. Use Grid, DockPanel, WrapPanel and a single vertical ScrollViewer for the current view. Avoid third-party UI libraries and assets. Validate brush contrast, focus, large text and WPF layout rounding on each monitor. Wire no connection behavior changes in this increment.

### 2. Layout, information architecture and presentation · medium complexity

Reorganize `MainWindow.xaml` into the Connection body, Settings and Help & diagnostics via UserControls or data templates. Move trust overlay into a navigable secondary view or an owned dialog. Keep `App.xaml` startup ownership and the Host process. Introduce a small presentation snapshot and a precedence function that maps existing `ReceiverView`, `OutputAvailability`, `OutputReadback` and local operation state to stable copy. Test combinations, especially connected + unverified, verified + unarmed, disconnected + previous verified status, stale recovery callbacks and USB loss with active controls. No presentation state may grant controls or alter protection thresholds.

**Important dependency.** `Refresh()` currently invokes `RecoveryPolicy.TryBegin` from the 100 ms Dispatcher timer. Preserve the operational cadence while decoupling view paints and text changes from that tick. A change to the coordinator or scheduling ownership should be a separate, measured follow-up. Do not stop the existing recovery tick merely because the view is hidden. Avoid holding the backend gate while formatting visual state and coalesce redundant dispatcher updates. [Refresh and automatic recovery](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/MainWindow.xaml.cs#L377) · [Recovery policy](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Transport/RecoveryPolicy.cs#L4)

### 3. Workflow improvements · medium complexity

After characterization tests, have the first-pair intent invoke existing start and invitation commands in sequence. Prefer binding only when adapter choice is unambiguous. Persist bounded nonsecret appearance and preferred-transport settings under a separate user-local settings file. Store an adapter identifier only when the user explicitly overrides, validate it on next launch and offer a new choice if it is missing. An address or IPv6 scope number is not the persistent identity. Defaults should work when no settings file exists. Preserve trust and preferences across portable versions, keep the existing DPAPI trust records and avoid parallel writers. Add accessible confirmations, actionable driver help and plain-language retry paths. Retain an explicit advanced adapter override. Test Wi-Fi and USB, including multiple plausible interfaces.

### 4. Capabilities that need backend changes · medium to high complexity

- **Pairing lifecycle.** Add explicit invitation close under the current authentication gate. Closing view, expiry, successful consume and concurrent new invitation must not invalidate an unrelated session. Expose a sanitized snapshot of attempt type and confirmed outcome, correlated to the current invite or saved reconnect. Ignore unrelated probes and bound retained state. Distinguish auth, expiry, listener, busy session and scoped transport errors. Display an authenticated peer name only after verified session assignment.
- **Inline USB reconnect and transport changes.** Build a Receiver lifecycle coordinator around current startup and shutdown, with neutralization, old transport retirement, socket and worker completion, safe reread of bindings and explicit rebind. Keep the current reopen action until those conditions are proven. Do not reuse a retired socket, unpin the USB interface or automatically switch transport. For a transport change while connected, explain session disconnect and retain pairing.
- **Offline trust access.** Reuse the DPAPI store and single exclusive lease. Offer a read-only trusted-phone list only with an ownership model that does not open a second live store or unexpectedly create a fresh identity. Present safe recovery if the store is locked or unreadable. Keep certificate renewal explicit and preserve transactional failure handling.
- **Compact recording.** Ship a safe relaunch workflow first. The current launcher sets `DRIVEBENCH_LATENCY_TRACE_DIR` before starting Receiver. App reads startup metadata, `RemoteReceiver` creates a static process-local recorder, and the separate Host reads its inherited configuration during startup. The compact save is guarded once and is produced during Receiver close and Host process exit. Setting the environment variable after opening the app would not reliably reconfigure either existing recorder or define a matched capture interval. The current Export Diagnostics button targets a separate full flight-recorder ZIP.
- **Recording start/stop proposal.** Expose a small confirmation explaining that Receiver disconnects the phone and releases output before relaunch. Pass a validated local capture directory through the existing boot path and launch only after the old Receiver and Host actually retire. Preserve trust and selected settings. Keep Recording visible wherever it affects an operation. At Stop and save, use orderly shutdown to flush both process files, verify expected captures, then relaunch with tracing off. Completion shows a folder action. On write failure report recoverable diagnostics, a missing Host file after forced termination, or a partial capture explicitly. Prefer a bounded directory count and local file visibility. Retain the current tool until this handoff is regression-tested.
- **Live recording later.** True mid-session start/stop without disconnect would require safely published recorder ownership in both processes, lifecycle signalling and cutover/flush arbitration, matched capture IDs and bounded buffers, and a test that neither process blocks on diagnostics when driving. Defer it. Keep export, redaction, file dialog and archival work away from the UI and hot paths. Do not silently upload anything.

[Recording launcher](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/tools/latency/Start-DriveBench-Application-Trace.ps1#L1) · [Receiver startup metadata](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/App.xaml.cs#L10) · [Receiver recorder](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Transport/RemoteReceiver.cs#L39) · [Host recorder](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Host/Program.cs#L10) · [One-shot compact export](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Core/LatencyTrace.cs#L73) · [Receiver shutdown order](https://github.com/zariouh/drivebench/blob/55bfd90d933fc7165a508f0858db575b69496b87/src/DriveBench.Receiver/MainWindow.xaml.cs#L461)

### 5. Verification and rollout · high release importance

Ship the visual and layout work on an isolated branch after approval. Keep the unchanged portable 0.3.42 package as the comparison reference. Before adding lifecycle capabilities, capture source-level behavior tests for pairing, discovery, readback classification, recovery budget and cleanup ordering. Add WPF screenshot comparisons of meaningful states at 100%, 125% and 150%, Windows High Contrast and large text. Check keyboard, dialogs and Narrator on Windows and inspect symbols, native title bar, work-area limits and QR readability.

Run the existing controller safety regressions and all stable transport, IPC, feedback, retirement and recovery tests in ordinary and capture-enabled Windows startup. Check that native IPC and feedback, Receiver-only tiering suppression, default Host tiering, optimized Host loop, precise movement wait, minimal diagnostics, XInput, USB, Wi-Fi, pinned trust, automatic activation, neutral barriers, watchdog and packaging remain intact. Keep the existing Android app throughout. Real USB and Wi-Fi, actual ViGEm/XInput, sleep/resume, phone backgrounding, mixed-DPI monitors and reconnection after a changed USB address need physical spot checks. The current steps are a proposal. No production code was touched.

## G. Risk and performance assessment

| Risk | Design mitigation and verification |
| --- | --- |
| “Connected” conveys false readiness | Combine two verified signals only for the Ready to drive headline. Test connected but unarmed, unverified, mismatched, recovering and stale snapshots. Prompt users to select a controller in-game without claiming game recognition. |
| Auto-adapter chooses VPN, guest network or incorrect USB interface | Apply existing eligibility first. Require an explicit choice when ambiguous. Respect scoped binding and keep Wi-Fi/USB distinct. Exercise multi-interface Windows and USB removal. |
| Lost trust or accidental disconnect | Eliminate global Escape disconnect. The safe action is the default in confirmations. Preserve the store and single owner. Test canceled, locked and failed writes, duplicate names, renewal and portable rollback. |
| Stale pairing or spoofed status | Mount labels only into the verified session snapshot. Protect expiration and cancellation inside the existing gate. Hide old QR immediately when invalid. Treat untrusted peer strings as display data and redact support exports. |
| Clipped UI and hidden status | Avoid fixed-height content rows, crop only with a recoverable vertical scroll, preserve focus, verify accessible names and test work area and DPI transitions. |
| UI creates a latency regression | Use one latest presentation snapshot and apply changed properties only. Maintain the current recovery cadence independently of UI paint. Skip redundant updates when minimized. Limit QR countdown updates to visible whole seconds, keep artwork static and avoid per-packet UI updates, effects and live charts. |
| Export or restart interferes with driving | Make recording/relaunch explicit and visibly disruptive. Await Host and socket retirement. Keep file operations off the UI dispatcher and hot paths. Verify stop-before-relaunch, partial-save reporting and failure recovery. |

**Performance comparison plan.** Compare the UI-only candidate against the published 0.3.42 package on the same Windows machine and traffic source. Run normal and compact recording builds separately. Measure closed/minimized, idle visible, live visible, settings open, resizing and help browsing. Keep transport and output configuration identical. Collect CPU, allocations, working set, dispatcher work, layout invalidations and UI update rate plus usual frame-age, IPC, fresh-output P95/P99, exceptional gaps and recovery counters. Separate background activity from deliberately interacting with the UI. Any new reproducible driving-path delay, missed retirement, new per-packet dispatcher work or lost wake/recovery evidence blocks rollout. Treat CI dry-run and physical XInput as separate checks.

**Usability check.** Give a first-time user a phone and a zipped package, then observe Wi-Fi pairing, return via saved PC, first USB, an unplug, and a blocked-driver recovery. Record successful completions, wrong actions, where help was needed and what status wording implied. Include a keyboard-only user and a user browsing with larger text. For returning sessions, check whether users can distinguish active controls, phone connected and controller unavailable without opening diagnostics. This review tests the proposal's assumptions before behavior is changed.

### Prototype verification completed

Chromium/Playwright exercised the offline pairing path, expired code, rejected authentication, saved reconnect, USB setup and loss, driver help, input recovery, Host recovery, disconnected trust, recording restart confirmations, keyboard dialog focus cycling and Escape restoration. It reported no external requests or JavaScript errors during those exercises. Four primary states fit the simulated work area across both target resolutions at 100%, 125% and 150%, for 24 checks. Five compact state checks at 424 × 380 kept the footer available without horizontal scrolling. Light/system switching and a forced-color state were checked in Chromium. This validates the prototype and layout intent. Native WPF UI Automation, mixed-monitor DPI changes, QR scanning and physical usability remain implementation-phase tests.

Calculated sRGB contrast for the suggested tokens was 15.91:1 for dark body text, 6.73:1 for dark helper text, 3.42:1 for the dark interactive outline against secondary controls and 8.10:1 for dark focus against those controls. Light body text was 14.24:1 and the control outline was 3.75:1. These checks apply to the specified pairs, with full visual and assistive-technology testing still required in the shipping app.

**Repository preservation.** All artifacts are outside the DriveBench checkout. The reviewed branch remained at `55bfd90d933fc7165a508f0858db575b69496b87`, with a clean working tree. The redesign is for review and no implementation commit, merge or release was made.
