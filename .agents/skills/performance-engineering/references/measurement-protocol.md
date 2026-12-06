# Measurement protocol

## Design the experiment

Write the question, baseline revision, candidate revision, single intended variable, controls, success/failure criteria, and evidence limits. Select a representative workload and a targeted stress workload only if needed. Prefer repeated matched runs with comparable warmup, duration, offered workload, environment, output path and instrumentation. Alternate order where feasible. A stress test proves behavior under that stress, not typical user experience. Compare actual shipped configuration, not merely engineering defaults.

## Record and compare

For each metric, retain definition, units, eligible sample count, time span, p50/p95/p99 (or intervals when histograms are bucketed), maximum, and count above meaningful thresholds. Compute rates against the correct denominator, e.g. 13 gaps / 15,700 eligible intervals * 1000 = 0.828 gaps per 1000 intervals. Do not mix rates from different state populations. When counts are small, say that observed ratios are noisy; avoid declaring a trend from two sessions. A zero count proves none observed in that exposure, not impossibility.

Use per-window distributions to investigate deterioration. If compact data cannot reconstruct windows, say so. Do not estimate event timing from histograms. If clocks differ, use matched sequence IDs and bounded alignment; report the actual uncertainty in cross-clock timing. Keep uncertainty separate from measurement resolution. If histogram bounds are exclusive, compute percentiles as the bucket containing the appropriate rank; report the bucket, not an interpolated value without justification.

Track correct work as well as speed: admitted, rejected, applied, verified, coalesced, expired, duplicate, missing, overwritten, recovered. For resource tests, record steady-state versus startup, process scope, sampling granularity, measurement duration, GC and allocation counts, thread/handle counts, RSS or working set, and CPU time/cycles. Coarse zero CPU readings do not prove no CPU usage. A higher working set alone is not a leak.

## Causal test and trade-offs

Use a mechanism-specific intervention: a toggle that changes only the suspected behavior, a forced boundary condition, a scheduling trace, a deterministic fault test, or controlled replay. Record positive controls and counterexamples. A runtime event on another thread is not direct proof of a pause; lock/wake evidence can establish the dependency. Compare workload and resources again after the change. Prefer an automatic compatible fallback to unsupported platform features when behavior and safety permit.

## Decision and report

Give verdict by metric, not a blanket "faster." Explain observed benefits, adverse effects, unresolved variables and required physical checks. If a benchmark uses different runners or different hardware, label that confounder. Preserve raw artifacts and exact commands or workflow links; a report is not a substitute for source evidence. If the user requests no more invasive capture, offer bounded remediation and practical ordinary-use validation instead of an endless diagnostic plan.
