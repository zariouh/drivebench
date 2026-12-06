# Acceptance evidence

## Build a claim ledger when the task warrants it

Use columns: requirement or claim; test/evidence; exact source/artifact; environment; result; residual limitation. PASS means the specified condition was observed. FAIL means it was exercised and did not satisfy the requirement. NOT RUN means it was not exercised (including blocked). NOT APPLICABLE requires a reason. Avoid treating a related test as proof of a different condition.

Examples:

| Claim | Evidence that supports it | Evidence that does not suffice |
| --- | --- | --- |
| Build succeeds | Actual build exit and output on target revision | Linter result or source inspection |
| Bug fixed | Relevant reproduction and regression boundary | Test that never exercises the old failure |
| Native UI visually polished | Actual rendered target UI inspected and refined | HTML concept or compile success |
| Automatic recovery works while minimized | Real fault injection during minimized workload | A static minimized screenshot |
| Diagnostic ZIP saves through native dialog | Complete save and inspected output | Dialog opened but filename field not accessible |
| Physical device works | Actual relevant hardware and workflow | Loopback, dry-run or emulator alone |
| Release is downloadable and matches build | Retrieved exact asset with checked digest and identity | Successful workflow alone or guessed URL |

## Review checklist by risk

Choose only applicable checks. For local code, inspect changed behavior, caller expectations, regression test and error handling. For stateful systems, exercise ownership, cancellation, concurrency, stale data, restart, shutdown and upgrade. For security-sensitive changes, check trust boundaries and secret leakage. For UI, inspect actual target renders, keyboard flow and state truthfulness. For performance, compare equivalent workloads and resource costs. For deployment, inspect exact artifacts, permissions and rollback. If a substantial feature moves a control or changes a state machine, use a capability-preservation matrix.

## Defect review

For each material finding, state severity, location, triggering conditions, observed or reasoned consequence, evidence, and a practical correction. Distinguish confirmed defect from hypothesis. Prioritize correctness and user impact; do not manufacture findings to appear thorough. Fix in-scope problems if authorized. If review-only, report findings and do not change code. A fresh review pass should challenge the favored solution, not rephrase its rationale.

## Evidence limits

Read actual source and test outputs where possible. Report test scope, skipped cases, environment constraints and exact artifact identity. Do not claim that a passing short test proves absence of leaks, rare races, or all hardware failures. For comparisons with unequal exposure, use rates and uncertainty. Where tests cannot run, give a reproducible next check or an honest limitation, not a fabricated result. Distinguish an automation-environment limitation from a demonstrated product defect.
