# Receiver 0.3.45 acceptance

**PASS** describes the stated condition in the stated test environment. **FAIL** means the condition was exercised and failed. **NOT RUN** includes checks still requiring actual hardware or a desktop environment with the relevant settings. **NOT APPLICABLE** is reserved for features intentionally outside this task. Earlier findings and stricter device acceptance remain available in the [0.3.44 checklist](../receiver-art-direction/ACCEPTANCE.md).

## A and B · Design integrity and visual quality

| Check | Result | Evidence |
| --- | --- | --- |
| Authoritative palette, typography roles and shared spacing, padding, geometry | PASS | [Resource specification](https://github.com/zariouh/drivebench/blob/integration/receiver-ui-redesign/docs/RECEIVER-DESIGN-SYSTEM.md), shared design dictionaries and XML consistency checks. |
| Semantic action, navigation, destructive, caption and selection styles | PASS | Shared WPF templates. Visible action centering checked in the native fixture. |
| No unjustified local visual overrides, static resource validation | PASS | XML checker passes live files and detects deliberately failing examples. QR color and size and native window geometry are content-specific. |
| Component gallery reviewed | PASS | Actual WPF controls in dark, light and enlarged text. Standard frame, caption, selection, dropdown, slider, status, disabled and destructive examples. |
| Balanced transport and Appearance controls | PASS | Native captures show content-driven choices, centered radio indicator groups and three proportional Appearance options. |
| Hierarchy, color, overall composition, whitespace and refinement | PASS | Windows studies and early application renders reviewed before tightening the final proportions and alignment. Light primary contrast and the QR/Copy relationship were corrected across shared layouts. |

## C · Native window

| Check | Result | Evidence |
| --- | --- | --- |
| Integrated themed title bar and one brand | PASS | Full-frame captures of the actual WPF application and packaged launcher. |
| Maximize capability removed | PASS | Win32 style lacks a maximize box. Native maximize and caption double-click messages failed to maximize the test window. |
| Real-shell Win+Up, top-edge Snap and every Windows management gesture | NOT RUN | Validate on the user's interactive Windows desktop. The production window has no resize or maximize capability. |
| Minimize and restore | PASS | Native system commands exercised both transitions. Independently, authenticated input continued while the active window was minimized. |
| Native system menu capability | PASS | Win32 system-menu style preserved; closure and minimize use native commands. |
| Physical dragging, actual Alt+Space and Alt+F4 keystrokes | NOT RUN | The Windows window retains WindowChrome caption and OS semantics. Actual keyboard gestures and multi-monitor manipulation require an interactive desktop. Graceful normal close was exercised. |
| Actual packaged full-frame startup and closure | PASS | Windows UI Automation used the extracted root executable. |

## D and E · Scroll-free layout and accessibility

| Check | Result | Evidence |
| --- | --- | --- |
| No application-owned scroll surface or hidden scrolling | PASS | XML check covers the application and templates. Appearance has three bounded items. Adapter and phone selection use pages. |
| Default pairing and preview complete | PASS | Native QR, copy/cancel, expiry, and observed-controls views. |
| Long adapter and phone lists | PASS | Native fixture navigated 40 candidates and 40 saved phones. Choosing the last adapter returned the selected item. Long identity fields retain their complete accessible text. |
| Important actions and warning flows retain access | PASS | Dedicated controller, diagnostics, pairing, trust and recovery flows. Large text has whole-section navigation with an explicit position. |
| Large text and compact layout | PASS | Native 150% and 200% text-size fixtures at 424 × 380 DIP. The extra 528 × 344 DIP fixture verifies both pairing pages and the large-text recording confirmation after a measured overflow was corrected. |
| Real multi-monitor DPI, Windows work-area transitions and 225% text | NOT RUN | Native fitting code and bounded-window fixtures cover structure. Perform actual Windows scaling and monitor transitions before stable promotion. |
| Dark and light, primary text and focus contrast | PASS | Native dark/light states and actual primary label brushes, with required palette pairs checked. |
| High contrast | PASS | Controlled WPF fixture exercises the Windows system-brush mapping. |
| Actual contrast theme switching and Narrator | NOT RUN | Hosted execution used controlled system brushes. The live Windows theme and screen reader need interactive verification. |
| Keyboard focus, accessible names and selection semantics | PASS | Native dialog safe-action focus, accessible Disconnect name, standard WPF radio and ComboBox semantics, and rendered pagination. |
| Full keyboard traversal and assistive-technology session | NOT RUN | Exercise the entire onboarding and recovery flows with keyboard and Narrator. |

## F · Functional and architectural preservation

### Connection, pairing and trust

| Check | Result | Evidence |
| --- | --- | --- |
| First-use local-network or USB instructions | PASS | Native setup, candidate selection, no-interface and address-waiting views. |
| New local-network and USB pairing on a physical Android phone | NOT RUN | The active native WPF fixture used a synthetic authenticated peer. Run the physical test below. |
| Receiver prepares an Ethernet-connected adapter | PASS | Extracted Windows package binds the remembered, validated address through a Windows network adapter. |
| Automatic preparation for a valid remembered binding | PASS | Packaged listener came up at the remembered adapter and address. |
| Invalid remembered identity and multiple candidate adapters | PASS | Real Windows identity probe plus native paged selection, including disabled or ambiguous states and choosing the last of 40 entries. |
| USB no interface and interface with no address | PASS | Distinct native WPF states and native scoped USB tests. |
| USB interface removed | PASS | Scoped socket-loss and retirement suite, plus the controlled Direct USB presentation. Physical unplug is separately unverified. |
| Changed adapter or address during an actual session | NOT RUN | Windows deterministic adapter-match cases ran. A connection with actual DHCP or USB renumbering was unavailable. |
| No implicit change to another transport or adapter | PASS | Strict transport and remembered binding validation, including rejection of ambiguous or different identities. |
| Active connection persists during discovery | PASS | Live native WPF adapter refresh retained the same authenticated Receiver and continued admitting inputs. |
| Explicit Stop and deliberate Start | PASS | Packaged WPF action opens and closes the same verified local-network listener. |
| Invitation, real QR content and copy | PASS | Authenticated pairing used a genuine invitation. The native WPF fixture renders the QR, and the extracted package copied a fresh pairing URI through the clipboard. |
| Physical QR scan and phone paste | NOT RUN | Scan the displayed QR and paste a fresh copied invitation on a phone. |
| Cancel and expire a pending invitation | PASS | Windows TLS regression rejects the cancelled and expired credentials. The native expired state conceals the code. |
| Apply a connection change while an invitation is live | NOT RUN | The existing scoped invitation invalidation and retirement owners were preserved. End-to-end verification of the confirmed change remains pending. |
| Saved reconnect without re-pairing and one-phone ownership | PASS | Existing saved-trust, live reconnect and second-phone eviction regression tests. |
| Disconnect retains trust, Forget revokes selected trust, identity renewal safeguards | PASS | Persistence and renewal regression tests. The actions still use the original owners and confirmation safeguards. |
| Restart and upgrade keep saved trust | PASS | Secure trust-store reopening tests, unchanged storage path and actual package restarts. Upgrade and reconnect with an actual phone remain pending. |

### Controls, lifecycle and diagnostics

| Check | Result | Evidence |
| --- | --- | --- |
| Automatic activation, neutral proof, no manual Resume or Start driving | PASS | Authenticated native WPF workload activated after neutral through a real named pipe and separate dry-run Host. |
| Active, paused, unavailable verification and confirmed mismatch remain distinct | PASS | Independent WPF presentation states and status delivery/readback regressions. A verification warning leaves control authority with the existing runtime. |
| Failure clears stale verification and warning outlives phone disconnect | PASS | Native controller failure and independent phone-disconnected/controller-warning states, plus Host fault-ordering tests. |
| Recovery clears the live failure | PASS | WPF regression recovers a separate Host and regains readiness. The controlled recovery and healthy states have distinct presentations. |
| Recent failure history in a ZIP after forced recovery | NOT RUN | Existing failure reporting and protected Host logs were preserved. A complete interactive failure-to-export path remains pending. |
| Check controls labels observed Windows output and shows its absence | PASS | Native fixtures for both conditions. The focused view only reads the current Host observation when visible and never adds XInput polling. |
| Authenticated Xbox Start/Menu behavior | PASS | Standard Windows game-button regression. |
| Minimize, Settings and modal dialogs preserve operation | PASS | Authenticated native WPF workload retains motion while minimized or navigating, and replaces a terminated Host from both minimize and a modal over Settings. |
| Inspecting connection settings leaves control attached | PASS | Native WPF workload checks the Receiver instance before and after real navigation and adapter refresh. |
| Confirmed connection changes safely retire active phone session | NOT RUN | Standalone approved transport retirement passed. End-to-end confirmation on a live physical connection remains to be exercised. |
| Closure retires controls and correct Host before exit | PASS | Active WPF close verifies the known replacement process had exited. Packaged root close and reconnect/retirement suites pass. |
| No orphaned processes or native workers in exercised shutdowns | PASS | Native Host retirement tests and 600 UDP cases spanning IPv4 and IPv6, including idle receive. |
| Repeated active WPF lifecycle leak soak | NOT RUN | Same-runner repeated packaged launches and exact WPF windows sampled CPU, memory, threads and handles. A longer production WPF soak with actual USB and driver remains pending. |
| Bounded USB and network shutdown | PASS | Scoped USB, TCP reconnect and native socket retirement tests. |
| Diagnostic export reachable before connection | PASS | Packaged WPF command opened the standard Windows Save dialog with the phone disconnected. |
| Complete diagnostic ZIP save after failed pairing and after disconnect | NOT RUN | Live failure/export and physical disconnect/export acceptance remain a separate end-to-end check. |
| Start and stop compact recording, show active state and locate saved files | PASS | Extracted package starts and stops by relaunching from Help, preserves compact recording paths and retires previous processes. The authenticated workload produces two recording files parsed by the existing tools. |
| Restart while paired preserves saved settings and trust | NOT RUN | Exact package start/stop exercised with remembered network settings. Store and reconnect suites pass separately. Repeat with a physically paired phone. |
| Normal startup disables recording | PASS | Packaged root startup and recorded/off comparisons. |
| Recording destination failure before restart | PASS | A disposable packaged test blocked directory creation, verified the actionable message, and kept the original process and listener active. [Windows failure probe](https://github.com/zariouh/drivebench/actions/runs/47672243835/job/146153818068) |
| Relaunch failure after cleanup | NOT RUN | The pre-restart destination failure was exercised. A failure to create the new process after cleanup needs a separate injection. |
| External recording tool, same format and parser | PASS | ZIP manifest retains the existing tool. Windows compact-diagnostic and parser checks validate the existing format. |
| Dedicated IPC, feedback, compilation settings and precise waits | PASS | Packaged runtime tests and managed fallback. Core, Transport and Host source diff empty against 0.3.44. |
| Live ViGEm/XInput and real game responsiveness | NOT RUN | Hosted runs used a dry-run controller. Physical driver and game test below. |

## G · Performance and delivery

| Check | Result | Evidence |
| --- | --- | --- |
| Matched timing and tail frequencies | PASS | Repeated authenticated 60 Hz runs against the unchanged published 0.3.44 reference and exact candidate. See numeric results and sample scope. |
| Native active WPF and minimized updates | PASS | Measured visible, minimized, preview, theme/navigation and adapter-settings states. |
| Physical desktop battery, game and long gameplay resource profiling | NOT RUN | Software resource observations apply to the tested Windows runners only. |
| Portable integrity, launcher and source revision | PASS | Exact Windows ZIP, internal digests and actual launcher verified. |
| Published ZIP, screenshot gallery and checksum | PASS | Downloaded assets independently checked against the CI artifacts and hashes. |

The [engineering report](README.md) links the workflows and detailed measurements for each acceptance boundary.

## Native visual coverage

All below are full-window WPF fixture captures, with real package startup captured separately. The file prefixes refer to the [individual native images](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-47671753656/verification/receiver-ui).

| Screen or condition | Result | Screenshot references |
| --- | --- | --- |
| First launch and Wi-Fi/local network setup | PASS | 01 and 20, plus 38 in light |
| USB setup, waiting for an address and USB lost | PASS | 18, 19, 13 |
| Saved-phone waiting and connecting | PASS | 05, 21 |
| Pairing and expiry | PASS | 16, 17, 32, 33 and 37 |
| Activation, healthy driving and input interruption | PASS | 06, 07, 08, 14 |
| Preview observed and unavailable | PASS | 22 and 23 |
| Current verification unavailable, mismatch, failure and Host recovery | PASS | 09, 10, 11, 12 |
| Settings, saved phones and Help | PASS | 02–04, 29, 30 and 36 |
| Recording and restart confirmation | PASS | 26 and 27 |
| Compact and larger text, whole-section navigation | PASS | 15, 25, 28 and 34–37, plus 40 and 41 for the shorter 200% text work area |
| Native hover, pressed and focus visuals | PASS | [Interaction-state screenshots](https://github.com/zariouh/drivebench/tree/evidence/receiver-045-gallery-47669576471/verification/receiver-design-045/gallery-states) |
| High-contrast mapping | PASS | 24 renders system brushes, and 39 shows the native menu selection check and highlight outline |
| Actual Windows desktop contrast settings, DPI transitions, Narrator and localized long strings | NOT RUN | These require an interactive desktop and the relevant system settings or localized strings. |

## Physical validation

Extract 0.3.45 to a separate folder and open the normal root launcher. Reconnect your existing Android 0.3.61-phase6 phone through Direct USB using saved pairing. Drive with touch and gyro. Verify readiness, disconnect/reconnect, and ordinary Receiver closure. For visual and accessibility checks, use the actual Windows display scaling and text size at normal and compact work areas, check system contrast themes, traverse the pages using the keyboard and Narrator, and check minimize, drag and system-menu behavior. The package retains the optional compact recorder in Help.
