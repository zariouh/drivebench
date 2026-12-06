# DriveBench Receiver design system

## Composition

The Receiver is a focused native WPF utility. The caption contains the controller mark, DriveBench wordmark, minimize and close. It uses WindowChrome with a non-resizable window that supports minimize. The normal window starts at 528 × 428 DIP and fits the active monitor work area. A shared bounded content column keeps the center of the window useful, with left-aligned instructions and compact content-sized actions. Distinct tasks have their own pages. On smaller work areas and at larger text sizes, section navigation presents whole sections without inert clipped controls or scrolling.

The native study compared a 636 × 414 landscape, 560 × 472 near-square and 452 × 600 portrait across connection setup, pairing, driving, controller preview and Settings. The landscape accommodates a QR and instructions side by side, but its width separates short activity facts. The portrait pairs comfortably in a vertical sequence and uses the most desktop height. The near-square retains the side-by-side QR and balances short statuses and action clusters. The final 528 × 428 proportions reduce the study's unused space while retaining space for the two related facts.

## Sources of truth

| Concern | Definition |
| --- | --- |
| Midnight and light palette, system high contrast, Windows text scale | [ReceiverAppearance.cs](../src/DriveBench.Receiver/ReceiverAppearance.cs) |
| Layout insets, control height and padding, icon dimensions, spacing and borders | [Layout.xaml](../src/DriveBench.Receiver/Themes/Layout.xaml) |
| Typographic roles, states, shared templates and semantic variants | [Controls.xaml](../src/DriveBench.Receiver/Themes/Controls.xaml) |
| Windows caption behavior and context-aware pages | [ReceiverCaption.cs](../src/DriveBench.Receiver/ReceiverCaption.cs) and [ReceiverPage.cs](../src/DriveBench.Receiver/ReceiverPage.cs) |

The dark palette uses `#101820` for the window, `#16232D` for surfaces, `#EDF3F7` and `#B0BCC8` for text, `#2C3C48` for dividers, and `#87DCC3` for accent. Light uses deliberate cool-white surfaces and a dark green accent. Status headlines use primary text and an independent status symbol. Typography uses a 16 DIP identity, a 29 DIP status role with a 24 DIP compact variant, 23 DIP page titles, 14 DIP standard text/actions, and 13 DIP supporting text. Windows text scaling multiplies these roles. Normal actions have a 34 DIP minimum height and 12 × 5 DIP padding. Primary actions carry emphasis. Ordinary actions use normal weight and centered labels. Disclosures open focused pages. Destructive operations use established confirmation.

The spacing rhythm uses 4 DIP between tightly related lines, 8 DIP before related items, 16 DIP between groups, and 24 DIP for the ordinary content gutter. Narrow layouts use a 12 DIP gutter and page navigation for whole groups. The caption uses a 40 DIP minimum and 44 DIP wide caption controls. The window uses real WPF controls and system commands.

## Content conventions

Connection setup uses compact radio buttons and a separate paged adapter chooser. Pairing reserves a white QR surface with the generated code's quiet zone. Live Windows observation has a focused Check controls view with a centered steering scale, while Settings, saved phones, timing and build information have their own stable entry points. Only the three fixed Appearance options use a drop-down. Saved-phone and adapter lists have explicit previous and next controls. Expensive work and operational recovery retain their existing owners.

Keep screen markup focused on state and content. The QR background and size are content-specific requirements. Native window dimensions and monitor fit, meter ranges, stroked glyph geometry and DPI rules are also explicit exceptions. Use the shared tokens for recurring control sizes, action padding, type and surfaces. The [XML check](../scripts/check-receiver-xaml.py) covers layout resource references and prohibited scroll and shell patterns. Its passing and failing fixtures exercise the checker. Native renders provide independent evidence for what the controls look like.
