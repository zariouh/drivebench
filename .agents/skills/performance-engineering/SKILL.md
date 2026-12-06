---
name: performance-engineering
description: "Investigate latency, jitter, throughput, resource usage, scheduling, garbage collection, runtime behavior, and performance regressions. Use for trace or benchmark analysis, responsiveness improvements, profiling, architecture optimization, long-session stability, and controlled A/B tests. Do not use benchmark ceremony for routine code or design questions without a meaningful performance concern."
---

# Performance engineering

Optimize the user-relevant path without compromising correctness, safety or reliability. Measurement must answer a specific question, not merely produce more metrics.

## Establish the comparison

1. Define the metric and boundaries: what starts and ends the measurement, clock, units, population and user relevance. Distinguish processing latency, inter-arrival gaps, pacing, deadline overshoot, resource consumption and end-to-end response.
2. Identify exact builds, configuration, workload, hardware/OS, session and recording policy. Establish a meaningful baseline. Match traffic and active states; separate startup, warmup, steady state, idle, recovery and export/teardown.
3. Inspect schema and actual traces. Check coverage, sample counts, missing/duplicated sequences, drops, overwrites, clock domains and censored events. Never invent samples from a compact histogram or correlate unrelated clocks without alignment bounds.
4. Localize the delay to the earliest supported boundary. Compare scheduling, queueing, lock contention, runtime compilation, GC, I/O, driver, transport and diagnostic overhead as hypotheses, not automatic causes.
5. Design the smallest discriminating experiment. Change one factor when feasible, repeat or alternate run order when variability matters, and use a synthetic stress case only for the mechanism it actually exercises.

## Interpret honestly

- Report sample counts, duration, percentile/tail metrics and normalized exceptional-event frequencies with denominators. Use compatible populations and bucket bounds. A lower maximum from a shorter run is not proof of improvement.
- Distinguish intentional pacing from unexpected delay; new work from repeated output; armed/active work from neutral/idle work; requested runtime settings from effective observed behavior.
- Temporal overlap suggests a lead. Establish matching thread/process, causal dependency, or a controlled perturbation before attributing delay to a particular mechanism. Separate execution, waiting, blocked and runnable-but-not-scheduled time.
- Preserve safety thresholds and functional workloads. Never improve a metric by suppressing work, excluding inconvenient intervals, weakening admission, changing sampling invisibly, or altering the definition without reporting it.
- Quantify trade-offs: CPU cycles/time, allocations, memory, handles, power/thermal behavior only if measured, correctness, compatibility and latency tails. Keep diagnostics bounded and optional where practical.
- Distinguish loopback/dry-run/emulator tests from real platform, driver and physical interaction. Do not claim movement-to-display or device battery performance from software-only measurements.

## Act and verify

Choose the narrowest supported optimization or mitigation. Preserve the baseline and a rollback path. Compare matched post-change evidence with recording on and off when relevant. Recheck the mechanism and safety behavior, not just the aggregate. If the benefit is unproven, retain that uncertainty rather than prescribing an unnecessary rewrite. For deeper analysis, use [measurement-protocol.md](references/measurement-protocol.md) and [trace-review.md](references/trace-review.md).
