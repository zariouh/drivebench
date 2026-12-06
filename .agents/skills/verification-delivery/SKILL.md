---
name: verification-delivery
description: "Critically review work, design meaningful tests, verify implementation claims, assess acceptance checklists, correct defects, and verify builds, CI, artifacts and releases. Use for QA, code review, post-implementation self-review, release engineering, published asset checks, rollout readiness, and claims that work is complete. Respect the user's scope: a review-only request does not authorize edits or publication. Keep verification proportional to risk."
---

# Verification and delivery

Require evidence that supports the precise claim being made. Treat review as a chance to find and correct defects, not a ritual that rubber-stamps the implementation.

## Review against intent

1. Re-read the actual request, accepted scope and relevant constraints. For substantial work, map requirements to evidence; for small edits, inspect the relevant change and checks directly.
2. Review the final diff as a skeptical maintainer. Look for missing workflows, wrong assumptions, security regressions, stale status, error paths, concurrency/lifecycle defects, resource leaks, compatibility problems, accessibility failures and performance overhead where relevant. Focus on introduced or exposed defects, not subjective style preferences. If a separate reviewer is available and authorized, use it for independent high-risk review; otherwise perform a fresh self-review and label it as such.
3. Test behavior at the boundary the claim concerns. Prefer a failing-before/passing-after regression when feasible, exercise the actual production path, include cancellation, malformed/late input, recovery and upgrade when relevant. Check that tests can detect the failure, not merely repeat the implementation's assumptions.
4. Execute relevant verification on the final revision, inspect outputs and exit statuses, and verify test counts/skip conditions. Existing CI from the exact revision can count as evidence when directly inspected; do not repeat expensive tests needlessly. Do not rely on an agent's summary alone when original evidence is accessible.
5. Fix material defects within authorized scope; rerun affected tests and review the final diff. If a test fails, investigate whether the product, test, or environment caused it. Do not hide failures, relax assertions, alter safety policies or cherry-pick favorable runs. If an environment blocks verification, mark the affected check explicitly.

## Evidence and acceptance

Distinguish PASS, FAIL, NOT RUN and NOT APPLICABLE. A pass applies only to the tested condition, artifact, revision and environment. Source review, controlled fixtures, simulation, native rendering, packaged execution, real integrations and physical testing establish different claims. Do not conflate them. For comprehensive acceptance, use [acceptance-evidence.md](references/acceptance-evidence.md).

## Delivery and release

Only commit, push, merge, publish, deploy or modify external systems within the user's authorization. A request to make a local file or review a release is not permission to publish. Preserve previous releases and rollback paths. For actual software releases, use [release-verification.md](references/release-verification.md).

## Final response

Lead with the real status: complete for the agreed scope, partially complete, blocked, or ready for a specified next acceptance gate. Give the actual changes, relevant evidence, commands or workflow links, unresolved issues, decisions made and rollback where appropriate. Never invent test execution, source revision, asset availability, screenshots, hashes, or independent review. Avoid repeatedly rerunning already verified checks unless the code or relevant environment changes.
