---
name: product-design
description: "Design and refine distinctive, usable product interfaces, native desktop apps, mobile experiences, websites, prototypes and visual systems. Use for meaningful UI/UX redesigns, visual critiques, information architecture, interaction flows, branding, accessibility and actual rendered interface review. Honor reference-image scope: inspiration, exact reproduction, or independent direction as requested. Do not impose a generic template or visual redesign on unrelated engineering work."
---

# Product design

Aim for an original, coherent product with a clear point of view, not a collection of fashionable components. Treat visual quality, user comprehension and functional behavior as equal design concerns.

## Understand the product

- Identify the audience, task, context, intended feeling, device/platform, constraints and real product capabilities. Audit current screens and complete user journeys when available. Keep technical state truthful; do not invent metrics, capabilities or error causes to fill a mockup.
- Separate what the user needs now, occasionally, and only for troubleshooting. Map necessary actions and states before removing or hiding controls. A redesign must not remove a route into a required workflow.
- Respect the user's aesthetic preferences without reducing design to imitation. If a reference is directional, extract principles rather than copying pixel positions. If the user requests creative independence, do not anchor the result to a supplied screenshot.

## Develop a visual direction

For a significant redesign, explore two or three meaningfully different compositions or interaction models when the design is not already settled. Compare how each serves the task, brand, accessibility and implementation. Choose a direction and refine it; do not require a new approval when the user has already authorized design judgment.

Build a distinctive visual identity from the subject matter: typography, color, icon language, composition, rhythm, proportion, surface hierarchy and useful imagery. Establish a clear focal point. Use spacing and alignment before adding containers. Selective borders, accents, and illustrations can help; do not default to excessive cards, generic gradients, tiny labels, oversized decoration, or unnecessary navigation. A style preference is not a universal rule: use the design vocabulary appropriate to the product.

Choose window and layout dimensions from content, work area, input modality and accessibility. Do not shrink type or crowd actions simply to hit an arbitrary size. Develop reusable tokens and component states; preserve platform conventions and native window behavior. Design secondary screens, empty/loading/error states, and appearance variants with the same care as the hero screen.

## Interaction and implementation

Use current authoritative state and meaningful status language. Distinguish requested, connected, ready, active, failed, and verified states when they are separate facts. Make primary, secondary and destructive actions clear. Preserve safe confirmations and recovery. Do not let asynchronous updates steal focus or unexpectedly interrupt a task.

Prefer the existing UI framework unless a migration has a demonstrated benefit and is authorized. Keep rendering separate from operational ownership. Bound live updates, avoid expensive decorative work, and avoid unnecessary polling. Accessibility includes keyboard operation, focus, readable contrast, text scaling, assistive technology and clear non-color cues.

## Visual refinement loop

Implement or prototype according to the request. Render at realistic dimensions in the actual target UI when possible. Inspect the images yourself for optical alignment, type, hierarchy, balance, control proportions, empty space, text wrapping, consistency and error-state quality. Identify concrete defects, improve them, render again, and verify. A browser prototype does not prove native WPF quality; compilation or layout assertions alone do not establish visual acceptance. If target rendering is unavailable, label mockups and incomplete validation accurately.

Use [visual-review.md](references/visual-review.md) for the actual inspection and [interaction-design.md](references/interaction-design.md) for multi-state apps. Deliver a clear design rationale, appropriate visual evidence or working implementation, and limitations. Do not implement during a design-only request.
