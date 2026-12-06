# Interaction architecture for multi-state apps

## Capability preservation

For each existing action, map the user's goal, authoritative owner, preconditions, side effects, new location and acceptance evidence. Preserve capability even if the presentation changes. Separate disconnected/setup, in-progress, success, warning, error, recovery, cancellation, and unavailable conditions. Where state is genuinely unknown, present the narrower known fact rather than a guessed explanation.

## Reduce effort

Automate safe, reversible routine preparation when already authorized and validated. Keep explicit control for exceptional situations. Do not silently switch transports, accounts, targets, modes, or trust settings. Opening a configuration page must not itself apply changes. Explain consequences of actions that interrupt a live task, require confirmation as appropriate, and preserve unrelated settings.

## Design for real data

Use actual names, values and validity where available, plus neutral fallbacks. Do not expose secrets in screenshots or logs. Distinguish received input from applied output and independent observation. Use contextual details rather than a permanently visible technical dashboard. Hide expired actions or clearly mark them unavailable. A prototype must label illustrative data.

## Lifecycle and performance

Keep safety and operational recovery independent of visual presentation, including minimized windows, secondary navigation and modal dialogs. Avoid changing a backend protocol to simplify status text. Live previews should read existing appropriate data, update at a bounded useful rate, and stop unnecessary rendering when hidden. Do not add expensive animations or continuous probes for decoration.

## Accessibility and native behavior

Support keyboard, screen reader semantics, meaningful accessible labels, text zoom, adequate contrast and target sizes. Keep focus stable across state updates; restore focus after dialogs. Preserve native window move, resize, minimize, close and relevant system controls. Use theme resources for light/dark/system/high contrast as appropriate. Do not substitute visual polish for accessibility verification.
