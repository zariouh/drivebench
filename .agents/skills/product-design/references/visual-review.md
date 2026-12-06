# Visual review and refinement

## Before drawing

Define the product's personality in specific visual terms and identify what generic aesthetics would be inappropriate. Select a typographic hierarchy, coherent palette, spacing rhythm, surface levels, icon family and accessible interaction treatment. Explore compositions rather than color swaps. Choose a layout because it supports the task, not because it is common. A small app may need one adaptive screen rather than a dashboard; a rich workflow may legitimately need navigation. Prefer the simplest structure that serves the real task.

## Inspect real renders

At actual use size (not just a zoomed presentation), inspect:

- Is the main message obvious within seconds? Are status, instructions and actions visually prioritized? Does branding have a purposeful, restrained identity?
- Do text baselines, icon sizes, stroke weights, buttons and panels align optically? Is line wrapping natural? Does whitespace connect related elements and separate unrelated ones?
- Are there competing headings, repeated information, unnecessary boxes, decorative empty space or default-looking controls? Are all secondary screens equally resolved?
- Are meaningful colors readable on actual surfaces? Do warnings communicate without overwhelming the interface? Can status be understood without color?
- Can the window fit the monitor work area at increased scale? Are long labels, localized strings and larger text usable? Inspect narrow, default and expanded sizes. Use a sensible single scroll region when needed; do not hide actions with clipping.
- Do focus, hover, pressed, selected, disabled, loading and destructive states look coherent? Verify keyboard flow, accessible names, dialog focus and system behavior. For native apps, check actual OS DPI/theme/high-contrast behavior where available; simulated text scaling is narrower evidence.

## Refinement procedure

Capture representative actual screens, critique specific issues, change the visual system or layout, capture again, and compare. Prefer fixing a shared component rather than patching every individual screen. Review visual and functional regressions after refinement. Stop when material defects are resolved or documented, not when a preset number of cycles is reached. Preserve design exploration evidence if useful to the user.

## Evidence boundaries

Label screenshots as concept, interactive prototype, controlled state rendered by production UI, or actual packaged live state. Do not claim a hardware workflow was verified merely because its controlled-state screenshot looks correct. For visual critiques without actual source or screenshots, say which parts are conceptual. Avoid numerical design scores that imply objective precision unless a rubric is agreed.
