# DriveBench Receiver design system

The approved DriveBench Receiver React reference defines the visual language. Its final CSS gives the logical desktop geometry. The Receiver uses native WPF and keeps the design reference out of the Windows runtime.

## Reference geometry

| Role | Desktop DIPs |
| --- | ---: |
| Initial window, when the monitor work area permits | 1280 × 820 |
| Integrated caption | 52 |
| Sidebar | 240 |
| Workspace left, top, right and bottom | 40, 40, 40, 28 |
| Navigation, secondary action and primary action minimum heights | 54, 44, 50 |
| Button, panel and dialog radii | 8, 12, 14 |
| Transport panel minimum height and column gap | 128 and 20 |
| Connection summary and controller strip minimum heights | 226 and 105 |
| Pairing QR tile | 246 × 246 |

The initial window fits its monitor work area. Native window commands handle resize, minimize, maximize and restore. The sidebar becomes narrower and then uses accessible named icons on smaller widths. Transport, pairing and instrument groups can stack. The workspace keeps its own vertical scroll path for content that exceeds the viewport. Dialog scroll is confined to the body so that confirmation actions remain available.

## Shared styles

- [ReceiverAppearance.cs](../src/DriveBench.Receiver/ReceiverAppearance.cs) is the source of theme colors, semantic colors, typography sizes and Windows text scaling. It uses the approved dark and light palettes and maps semantic roles to system colors in high contrast.
- [Layout.xaml](../src/DriveBench.Receiver/Themes/Layout.xaml) defines recurring spacing, control dimensions, typefaces and corner radii.
- [Controls.xaml](../src/DriveBench.Receiver/Themes/Controls.xaml) defines semantic buttons, badges, selection panels, indicators, focus outlines, caption and panel composition.
- [Icons.xaml](../src/DriveBench.Receiver/Themes/Icons.xaml) contains the reference Lucide 0.468.0 geometry. The package includes the Lucide license. Inter Latin 400, 500, 600 and 700 are the reference Fontsource outlines in WPF-compatible font files. The package includes the SIL Open Font License. WPF has a Segoe UI fallback for unsupported characters.
- [The XAML checker](../scripts/check-receiver-xaml.py) catches local typography or color drift in screen markup, missing or duplicate shared keys, extra scroll surfaces, horizontal scroll and departure from the resizable reference shell. QR contrast, individual instrument geometry and the static theme samples have specific visual requirements.

The dark palette uses #10171F for the workspace, #0E151D for navigation, #17212B for the caption, #17222D for panels, #202E3B for raised surfaces, #EDF3F7 for text, #A8B6C4 for supporting text, #2D3D4B for structure and #A4EFD1 for accent. The selected navigation cue uses a narrow rule and #213735 dark or #D6E9E1 light fill. Keyboard focus has its own outline. Headings use the 38 DIP role. Body and actions use 16–17 DIP, and supporting labels generally use 14 DIP. Native text metrics and pixel rasterization are compared through screenshot evidence.

## Capability map

| Presentation | Operational owner |
| --- | --- |
| Connection and adapter chooser | Receiver adapter discovery, revalidated remembered connection, existing scoped preparation and explicit change. Selected and bound connections remain distinct. |
| Pairing and expiry | The authenticated Receiver owns the QR payload, deadline, cancellation, regeneration and connection proof. Sidebar navigation preserves the current invitation. |
| Connected, blocked and controller preview | The Receiver view owns phone and control eligibility. The existing Host status and XInput readback supply the preview. Warning states can label a last submitted report separately. The meters perform no XInput polling. |
| Saved phones | The trusted-device store and existing confirmation guards own individual or collective removal and identity renewal. |
| Diagnostics | Existing Host preparation and recovery, build identity, connection and driver guidance, export, compact recording, restart and folder access. |
| Settings | Existing theme persistence and explicit Receiver start and stop. |
| Caption and closure | Native Windows commands and existing bounded Receiver shutdown. Input supervision continues independently of the visible page. |

Native UI fixtures provide controlled states for visual review. Their sample identities, addresses and input reports are confined to the verification project.
