# Systematic debugging

## Establish the failing observation

Record expected versus observed behavior, exact revision, relevant configuration, environment, timestamps and reproduction. Preserve the original failure evidence before restarting or changing settings. Inspect the first causal error, not just downstream error text. Determine whether the failure is deterministic, intermittent, configuration-dependent, or only reported. Avoid equating failure to reproduce with a fix.

## Localize before changing

Trace a single affected unit of work through boundaries using reliable identifiers: request ID, sequence, generation, session, process or thread. Compare with a healthy example and the exact previous known-good version. Verify whether a boundary's evidence is absent, dropped, overwritten, sampled or genuinely contradictory. Record the last confirmed good boundary and the first confirmed bad boundary. This localizes the problem; it does not necessarily identify the ultimate cause.

## Hypothesis and experiment

Construct a short list of candidate mechanisms. For each material candidate record supporting evidence, counterevidence, what it predicts and the smallest experiment that distinguishes it. Prefer controlled conditions with one changed variable. Use existing instrumentation first. If additional diagnostics are needed, bound their cost and protect sensitive data. Avoid repeatedly asking the user for complex manual captures that cannot discriminate between candidates. When exact attribution is impractical, provide practical mitigation options and state residual uncertainty.

## Correction

Add a test or harness that fails on the relevant old behavior when feasible. Ensure the test exercises the actual affected boundary and can distinguish the bug from the intended behavior. Fix the causal mechanism, or implement an explicitly described containment strategy. Keep the change narrow. Check neighboring paths for the same bug pattern when justified; do not turn one defect into an unsolicited rewrite.

Run the reproduction on the corrected implementation, the relevant regression checks, and failure/cleanup scenarios. Review any change to test assertions, waits or fixtures for the possibility of hiding the defect. If the correction fails, return to the evidence and update the hypothesis. After repeated unsuccessful patches, reassess the architecture and whether the diagnosis is wrong; do not stack speculative patches.

## Report

Use: observed failure; localized boundary; confirmed mechanism or unresolved candidates; test/fix; before/after evidence; limitations; residual failure handling. Explicitly separate workaround, mitigation and root-cause correction. Where no hardware or reproduction is available, report the strongest proven narrower conclusion and the next discriminating check.
