# DriveBench Receiver 0.3.45 design-system review

## Baseline

The comparison package is published Receiver 0.3.44 / Host 0.3.33 at `74583a5f8faf7352a7b6e90524e40c9526a144d9`. Its ZIP SHA-256 is `5a3a8a757d74415b44b2c4698cf2ad26fde8c39340ff84ba4ebf3ae479051d38`. The design branch retains the subsequent repository Skills and project-guidance commit `73a69526303daa7328e2426ab21b1d845e2be23d`. The existing Android and Host are the compatibility reference. [0.3.44 engineering report](../receiver-art-direction/README.md) · [0.3.44 acceptance](../receiver-art-direction/ACCEPTANCE.md) · [0.3.44 package](https://github.com/zariouh/drivebench/releases/tag/windows-receiver-redesign-v0.3.44)

## Diagnosis and composition

The earlier choices were large chiefly because their layout stretched equal columns around short labels. The template also imposed large padding and semibold emphasis on nearly every action. The full-width appearance picker had an explicit width despite three short options. Page-level dimensions and spacings accumulated independently, helped by a body that could scroll. Native Windows chrome and a separate product header both carried the application identity.

The redesign uses content-sized controls, one integrated caption and a shared bounded alignment column. The three native studies compared landscape, near-square and portrait arrangements across setup, pairing, driving, controls and Settings. Landscape makes the side-by-side QR efficient but lets short facts spread apart. Portrait gives the QR its own vertical space and consumes the most work-area height. Near-square retains the QR relationship and fits a tighter footprint. Final window dimensions are 528 × 428 DIP, with further fitting to the monitor work area. The theme retains midnight blue and restrained mint. Colored status symbols sit beside neutral headings, boldness is reserved for hierarchy, and ordinary labels and narrative type remain comfortable to scan. [Windows composition study](https://github.com/zariouh/drivebench/actions/runs/47665127496)

The native gallery exposed a light-mode foreground inheritance defect on mint-family primary actions. Explicitly binding the common label renderer to the semantic foreground corrected it. After the initial application pass, a native resource check identified a number where WPF required a GridLength. A larger-text check then exposed a status heading that constrained the page below it and a QR expiry label that took space from instructions. Typed resource values, moving the heading onto the section layout, and giving large-text QR and instructions complete sections addressed the underlying causes. Normal-size pairing stays side by side.

## Workflow ownership

| Workflow | Placement and behavior |
| --- | --- |
| Setup, validation and explicit preparation | The main page shows compact transport choices. A paged adapter chooser selects an actual enumerated adapter. The existing remembered-binding, discovery, preparation and stop paths keep their authority. |
| Pair, copy, cancel and reconnect | The existing actual QR generator and invitation lifecycle serve a dedicated pairing view. A large-text layout can page complete instructions separately from the code. Saved pairing and trust remain with the existing store. |
| Driving, controller warnings and controls preview | The main status shows the current authority, connection and Windows verification separately. A focused preview uses the existing observed report while visible. The USB-loss fixture and presentation explicitly agree on Direct USB. |
| Settings, saved phones and confirmation | Appearance has three bounded choices. Saved phones advance one item at a time and address exact trust IDs for revocation. Existing destructive confirmations remain in place. |
| Diagnostics, timing recording and build information | Help reaches troubleshooting, export, timing and build information. Restart-based timing uses the established shutdown and relaunch path. Long diagnostic output can be copied or exported. |
| Minimize, dialogs and close | WindowChrome supplies native caption dragging and system commands. The shell and modal confirmation share caption and button styles. Operational recovery and the Host retirement path retain their existing owners. |

## Verification boundaries

Controlled WPF fixture captures exercise real controls and the native HWND. Packaged Windows checks use the extracted root executable. Live authenticated Windows regression workloads use a dry-run controller for reproducibility. Physical Android, gameplay, driver and system accessibility checks have a separate scope from this hosted Windows evidence.
