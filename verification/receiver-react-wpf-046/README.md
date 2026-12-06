# DriveBench Receiver 0.3.46 native visual review

The Windows Receiver now renders the approved React design using native WPF. It keeps the 1280 × 820 DIP desktop composition when the work area permits, including the 52 DIP themed caption and 240 DIP navigation rail. The portable entry point remains `DriveBench.exe`.

| Component | Revision |
| --- | --- |
| Reference Receiver 0.3.45 / Host 0.3.33 | `babfb4baf0a1090148765f4ce07ed7f8c626e9a3` |
| Candidate Receiver 0.3.46 / Host 0.3.33 | `a88dc4a961336ae59f455c9cdf1a9876b8b77b59` |
| Existing Android | 0.3.61-phase6 |

[Implementation branch](https://github.com/zariouh/drivebench/tree/integration/receiver-ui-redesign) · [Exact-source Windows verification](https://github.com/zariouh/drivebench/actions/runs/47689851928) · [Shared design system and capability map](https://github.com/zariouh/drivebench/blob/a88dc4a961336ae59f455c9cdf1a9876b8b77b59/docs/RECEIVER-DESIGN-SYSTEM.md)

## Visual comparisons

[Download the React/WPF comparison ZIP](https://raw.githubusercontent.com/zariouh/drivebench/evidence/receiver-react-wpf-v046/verification/receiver-react-wpf-046/DriveBench-React-WPF-Comparisons.zip)

The ZIP includes full native HWND captures, full browser references, unscaled pairs, modal crops, several pixel differences and both geometry records. The browser reference was built with the supplied lockfile and captured in Chromium with its review controls hidden. The native fixture rendered the production window, themes and content with controlled states on Windows Server 2022. Its temporary display mode gives the window a sufficient work area. Native modal captures contain the actual dialog HWND. A native maximized window uses the Windows work area.

![Dark reference and native state comparisons](dark-overview.png)

![Light reference and native state comparisons](light-overview.png)

The first native fixture ran on a constrained desktop and could only measure the compact composition. The full-size fixture then established the following reference bounds. [Measured geometry](bounds.txt)

| Element | React | WPF |
| --- | --- | --- |
| Window | 1280 × 820 | 1280 × 820 |
| Caption | 1280 × 52 | 1280 × 52 |
| Sidebar | 240 × 768 | 240 × 768 |
| Workspace content origin | (280, 92) | (280, 92) |
| Transport choices | 470 × 128 | 470 × 128 |
| Transport choices top edge | 210.78 | 211 |
| Connection summary top edge and height | 366.78 and 226 | 367 and 226 |
| Active status strip top edge and height | 210.78 and 104.98 | 211 and 105 |

Pixel samples agree on the main dark and light workspace, caption, navigation, selected navigation, panel and selected transport fills. Inter Latin is embedded with its SIL Open Font License. Native Windows font hinting and letter spacing produce small glyph-width and baseline differences. Button labels and icon groups are centered, and desktop dimensions remain tied to the approved reference.

### Corrections after native rendering

- The full-size comparison showed that a standard WPF scrollbar made dark pages look outlined and removed 17 DIP of content width. The shared workspace now uses a themed overlay scroll track. WPF keeps keyboard and accessibility scroll support.
- The first active preview extended 10 DIP below the approved panel. Pedal spacing and panel padding were adjusted after comparing the actual tracks and panel edges. Verification warnings use the more compact dimensions specified by the reference CSS.
- The first Settings and Diagnostics renders exposed default-looking disclosure controls and left-weighted recording actions. Diagnostics now uses the reference chevron disclosure and right-aligned actions. The saved-phone identity explanations have the reference reading width.
- At 200% text on a 600 × 460 DIP window, the first pairing title broke inside a word, the caption descriptor clipped and the copy label exceeded its container. The next capture confirmed that the badge and actions reflow, the caption keeps the wordmark and native commands, and pairing content remains reachable by scrolling.
- USB loss now presents a primary Check again action within the setup composition. The typed USB binding and existing safe reconfiguration path still own reconnection. The USB pairing panel uses its matching icon and tethering instructions.

Deliberate production differences include real or explicitly unavailable input and output observations, real pairing QR data, native window controls and no simulated connection or playback controls. Readback status differs when the controlled states supply different observations. The native pairing panel has no sample-code disclaimer, which removes roughly 29 DIP from the sample React composition. Native dialogs omit the demonstration notices. The native Settings view preserves administrative Receiver controls and the diagnostics page exposes operational tools.

## Operational boundaries

The UI uses existing authenticated discovery, trust, invitation, activation, controller and recovery owners. The connected meters use the current Windows observation when available and explicitly label a last submitted report when readback cannot be verified. They make no additional XInput calls. The visual update cadence stays at 100 ms and presentation work is suspended while minimized. The same operational tick continues recovery with the window minimized or a dialog open.

The patch is confined to Receiver presentation, Windows workflow and packaging support, tests and documentation. Host, Core, Transport and Android source match the 0.3.45 reference. The native package keeps Receiver-only tiering suppression, normal Host tiering, dedicated native movement IPC and feedback, optimized Host output, precise waiting with fallback, minimal diagnostics, and the original controller timing and safety policies.

## Evidence and rollback

[Acceptance checklist](ACCEPTANCE.md) · [Reproduce visual pairings](build-review.py) · [Comparison ZIP checksum](comparison-sha256.txt)

To roll back, close the candidate and open `DriveBench.exe` from a separate extraction of Receiver 0.3.45. The portable package uses the existing Windows settings and trust locations. [Receiver 0.3.45 ZIP](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.45/DriveBench-Windows-Receiver-0.3.45-Host-0.3.33-x64.zip)

## Before and after

[Download the side-by-side packaged startup captures](DriveBench-Receiver-Before-and-After.png)

Both windows were launched through the actual portable executables. The CI desktop constrains the 0.3.46 package in this particular image, while the controlled galleries above use the full 1280 × 820 desktop reference. The 0.3.45 caption, compact navigation and small selection controls give way to a full-width themed caption and stable navigation rail. Both connection methods have room for an icon, a descriptive line and a separate selection cue. The active workspace shows phone connectivity, Windows verification and the controller position separately. Saved phones, Diagnostics and Settings each have a stable destination.

## Verified delivery

[Windows ZIP](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.46/DriveBench-Windows-Receiver-0.3.46-Host-0.3.33-x64.zip) · [Native WPF screenshots](https://github.com/zariouh/drivebench/releases/download/windows-receiver-redesign-v0.3.46/DriveBench-Receiver-WPF-Screenshots.zip) · [Release page](https://github.com/zariouh/drivebench/releases/tag/windows-receiver-redesign-v0.3.46) · [Publication workflow](https://github.com/zariouh/drivebench/actions/runs/47696027820) · [Performance and resource measurements](PERFORMANCE.md) · [Release verification](release-verification.txt)

The downloaded Windows ZIP contains 434 entries and 433 verified internal digests. Its SHA-256 is `35356a041a4e89fc8867f8640efb382903c2319a3249b629972cd0334e284632`, identical to the ZIP tested in the packaged UI job. The separate gallery has 63 native screenshots, byte-identical to the exact-source captures. The gallery geometry matches after normalizing Git's line endings. The release is an isolated Windows prerelease.

For physical confirmation, extract the complete ZIP to a separate directory. Open `DriveBench.exe`, reconnect the existing Android 0.3.61-phase6 with direct USB, and use touch and gyro as usual. Observe the preview with a real Windows controller, then test a cable reconnect and graceful close. Diagnostics provides optional compact timing recording. The automation covered synthetic Windows runs, so real controller hardware, physical gameplay, Narrator and additional monitor DPI combinations remain open.
