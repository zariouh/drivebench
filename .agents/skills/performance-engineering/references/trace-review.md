# Trace review checklist

## Intake and coverage

Read real attached data or exact trace files, not a remembered report. Confirm version, source revision, session identity, transport, process identity, clock domain, state transitions and start/end coverage. Decode fields using schema/source from the recording's revision. Inspect the matching producer and consumer coverage counters. Confirm whether a trace records all events, histograms, a sampled subset, or a bounded exception ring. Zero timestamps can mean unavailable rather than instantaneous.

## Reconstruct a failure

Join consecutive stages by stable keys. Determine first delayed boundary and last known timely stage. Compare consecutive inter-event intervals to distinguish upstream batching from downstream delay. A group of stale packets arriving together can explain age rejections without proving why the transport delayed them. A packet observed at a capture point has not necessarily reached application admission or game output.

For worker stalls, distinguish time pending eligible work, wake deadline, wait entry/return, scheduling state, lock acquisition, selection, submission, verification and publication. Confirm whether an event row represents the last wait only or the entire gap. A missing wait record is not proof of a particular wait mechanism. When traces cannot localize a smaller tail event, report it without speculative attribution.

## Feedback and timing

Break generation-to-send into intentional pacing, queue/worker pickup, deadline overshoot and actual send call where the schema supports it. Compare eligible deadline lateness separately from generation delay. Coalescing/replacement may be expected but must be counted with the correct population. Do not treat a feedback timing interval as forward-input latency or assume feedback is on every forward-input critical path.

## Diagnostic overhead

Inspect collection scope, sampling, file writes, allocations, export time and shutdown behavior. Compare minimal and detailed modes with the same execution settings. Recording may perturb a system; temporal proximity to export is only a hypothesis unless a matched comparison supports it. Do not recommend disabling operational safety or essential fault checks to reduce recording overhead.

## Deliverable

A concise trace report should identify the matched test setup, population, coverage and limitations; compare meaningful metrics; explain exceptional events using exact boundaries; classify evidence vs hypotheses; recommend a justified next action. Use source links or file references. If different components changed together, explicitly say that the comparison cannot isolate their individual effects.
