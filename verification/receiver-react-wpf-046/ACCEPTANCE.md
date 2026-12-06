# Receiver 0.3.46 verification

Reference source `babfb4baf0a1090148765f4ce07ed7f8c626e9a3`. Candidate source `a88dc4a961336ae59f455c9cdf1a9876b8b77b59`.

A controlled WPF capture verifies what the production view renders from a supplied state. Live Windows integration tests exercise Receiver and Host behavior using authenticated synthetic input. Packaged tests exercise the actual portable ZIP. Physical USB, ViGEm and gameplay are a separate verification boundary.

| Requirement | Result | Evidence and scope |
| --- | --- | --- |
| Shipped native WPF shell and resizable 1280 × 820 DIP reference | PASS | Full HWND captures at reference size, with measured 52 DIP caption, 240 DIP sidebar and workspace origin at 280 × 92. Native Windows system commands verify minimize, maximize and restore. |
| Dark and light screen rendering | PASS | Full-window pairs for all shared setup, pairing, output, trust and settings states. Compare pixel samples from both renderers and inspect the [visual review](README.md). |
| Window closing and Host retirement | PASS | Included in the live WPF workload and extracted package checks. |
| Native caption and window commands | PASS | Native maximize, minimize and restore exercised, with caption accessible names and full-window captures. |
| Manual Windows Snap, Alt+Space and drag across monitors | NOT RUN | The Windows runner uses one virtual monitor. These scenarios remain suitable for an interactive Windows check. |
| Transport selector semantics, keyboard focus and confirmations | PASS | Native radio automation peer identifies Wi-Fi / LAN and checked state. Native dialogs set initial focus to Cancel. Explicit focus templates and dark/light/high-contrast captures. |
| Text size and constrained work area | PASS | Actual WPF at 600 × 460 DIP using the same 200% text-sizing resources, with layout reflow and programmatic scroll. |
| Multiple monitors and 125%, 150%, 200% OS DPI | NOT RUN | The CI display provides a virtual Windows monitor. The 200% text fixture exercises application text scaling independently of OS DPI. |
| High-contrast rendering | PASS | Native WPF high-contrast path uses Windows system color resources. |
| Independent Narrator and OS high-contrast session | NOT RUN | The render fixture does not exercise a separate assistive-technology session. |
| Keyboard-only complete workflow | NOT RUN | WPF focus and accessible names were tested in individual controls; a complete end-to-end keyboard-only flow remains to be verified. |
| Prepared LAN adapter and automatic remembered startup | PASS | Windows NLM adapter validation and actual listening port check in the extracted package. |
| Explicit Stop | PASS | Packaged UI Automation invokes Stop and verifies listener retirement. |
| USB prerequisites, USB address, USB loss and no silent LAN switch | PASS | Visual states and Windows synthetic USB integration; the connected phone and cable paths are physical follow-up. |
| Adapter inspection during driving | PASS | Live WPF opens connection settings, refreshes adapters and checks session identity and continued authenticated input. |
| QR generation and pairing navigation | PASS | Live WPF opens the actual invitation and QR, navigates through Settings, and uses that invitation with an authenticated peer. |
| Invitation expiry, cancellation and saved-phone reconnect | PASS | The authenticated pairing/lifecycle suite covers these ownership paths. Actual native expiry is also rendered. Manual phone QR scan is outstanding. |
| Forget one, forget all and renew identity | PASS | Authenticated Windows trust regression suite. Native confirmation and empty/populated trusted-device captures. |
| Authenticating, genuine neutral and automatic activation | PASS | Pairing and neutral-proof Windows regressions; live WPF workload observes both peer and Receiver armed. |
| Controller preview provenance and Xbox Menu | PASS | Production preview drawn from a controlled observed report with an asserted Menu bit. Missing readback shows unavailable or explicitly last submitted. An actual ViGEm output is unverified here. |
| Interrupted input, unavailable verification, mismatch and Host recovery | PASS | The four conditions render individually. Synthetic native states exercise the production presentation. Live Host replacement and fault ordering use separate execution tests. |
| Host recovery while minimized and while a modal is open | PASS | Authenticated dry run kills each Host, waits for actual process exit, observes automatic replacement, and checks dialog/page visibility. |
| Recording start and stop, export completion and normal relaunch | PASS | Actual extracted candidate in a path with spaces and Unicode, driven by native UI Automation. |
| Recording startup failure handling | NOT RUN | The normal path and existing cleanup are exercised. A deliberately unwritable recording directory or failed relaunch was not injected for this revision. |
| Diagnostic export file-picker workflow | NOT RUN | Export handler and analysis format preserved. Automated exercise does not yet drive the Windows Save dialog. |
| Dedicated IPC and feedback, Receiver-only tiering, targeted Host optimization and precise wait | PASS | Windows build suites exercise production defaults and precise-wait boundary cases. Compare checked packaged runtime configs with the baseline. |
| Controller lifecycle, retirement and freshness policy | PASS | Windows integration, UDP retirement, watchdog, receiver lifecycle, reconnect and controller-button suites. |
| Matched runtime and resources | PASS | Same-runner dry-run controls for 0.3.45 versus 0.3.46 with bounded recording; matched WPF sessions, package idle observations and controller timing. |
| Physical Android, ViGEm/XInput, cable disconnection and GPU/display behavior | NOT RUN | Use the isolated Windows prerelease with Android 0.3.61-phase6 for hardware confirmation. |
| Release ZIP, digests and download availability | PASS | See the downloadable release and byte-level verification in the [review report](README.md). |
