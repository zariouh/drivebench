# Decision workbench

Use for important choices with uncertain outcomes or competing constraints.

## Define the choice

- Decision: what must be selected now, versus what can be deferred?
- Success: observable user outcome, not implementation activity.
- Constraints: non-negotiable; preferences: negotiable; assumptions: require evidence if decisive.
- Authority: advice, analysis-only, authorized implementation, or authorized external action?
- Cost of a wrong choice: time, money, trust, reliability, security, opportunity, reversibility.

## Evidence record

For each decisive claim, note the source and scope, whether directly inspected, whether current, and what the evidence cannot prove. Prefer original measurements or primary documentation; source reputation alone does not prove applicability. Check contrary evidence and compare like with like. If a source cannot be inspected, explicitly limit the claim.

## Compare options

Use criteria suited to the task. First eliminate options that fail requirements. Then compare the remainder by user benefit, maintenance, cost, implementation effort, risk, and reversibility. Include the status quo when viable. Avoid arbitrary weights unless the user supplied them or you label them as a proposed judgment. Test whether reasonable changes in weights reverse the recommendation.

## Challenge the favorite

Write the strongest good-faith objection. Ask which observation would make the favorite wrong; whether the comparison has confounders; whether a simpler approach offers the same value; and whether the proposed action solves the actual user problem. Distinguish a lack of evidence from evidence of absence. If remaining uncertainty could change the choice, propose the smallest discriminating experiment or useful conditional path.

## Deliver

For large decisions, a useful response has: recommendation; why it fits; serious alternatives; evidence and assumptions; risks or compromises; next action; reconsideration trigger. If analysis-only, do not implement. If implementation is authorized, proceed within the approved boundary without asking ritual questions.

Example: a new runtime optimization removes a synthetic timing tail but normal traffic never exercises that path. Recommend retaining it only if its compatibility, safety and cost fit the goal. Do not claim a blanket latency improvement from the synthetic result. If the user has explicitly chosen it, implement with safeguards and verify the policy, not a repeated debate about the original choice.
