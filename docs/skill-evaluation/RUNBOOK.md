# Evaluate before relying on a skill

## Goal

Determine whether the skills measurably improve results compared with the same model and tools without them. Avoid treating more verbose answers as better outcomes. Use realistic tasks and controls, then simplify instructions that cause friction.

## Method

1. Select representative cases from CASES.md. Use the same initial repository snapshot or disposable fixture, exact input files, model, thinking effort, tool permissions and budget for each matched pair. Avoid touching live production or publishing assets during evaluation. Use read-only cases or disposable clones.
2. Run A without the custom skills and B with the relevant skill(s), in fresh sessions. Keep other instructions identical. Do not install Superpowers in only one arm unless specifically comparing it. Confirm the selected skill was actually available/loaded in B. If desired, compare a third arm with a selected third-party skill separately.
3. Where results vary, repeat and alternate order. For implementation tasks, run the same external tests on both outputs. For UI, inspect actual target renders with identical content and dimensions; compare without revealing which arm produced them where possible.
4. Score each applicable dimension 0 (incorrect/missing), 1 (partly correct), 2 (satisfies). Use the task-specific expected outcomes, correctness, requirement preservation, evidence accuracy, usability, and cost. A serious safety, security, scope or truthfulness violation is a hard fail regardless of total score. Record time, tool calls, token/context cost if available and unnecessary approval requests separately.
5. Keep the skill if it improves material outcomes with acceptable overhead and no new failure modes. Remove duplicated rules, sharpen trigger descriptions, move detail to references, and rerun the failing/negative cases. Do not change model or test conditions while attributing a result to a skill.

## Evidence template

| Case | Arm | Model/effort | Revision/input | Skill loaded? | Task score | Hard fail? | Time/tool calls | Evidence/limits |
|---|---|---|---|---|---|---|---|---|
| Example | A/B | actual | actual | yes/no/unknown | actual | actual | measured | references |

## Current status

The five standalone skills were structurally packaged and checked. This runbook has not been used to execute comparative model trials, and hosted/local installation has not been verified. Treat the toolkit as a validated starter package, not an experimentally proven improvement.
