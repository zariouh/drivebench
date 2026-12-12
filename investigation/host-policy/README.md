# Host compilation policy lab

Run the investigation workflows on the existing `investigation/cross-phase-ipc` branch. The published Receiver, Host and runtime binaries are the reference. The harness retains the OutputSlot correction and Receiver IPC startup preparation.

## Experiments

- `host-policy-replay.yml` runs the A/B/C comparison without extra Host preparation. The published runs copy the original package for each fresh process. A keeps the Host configuration exactly, B sets `System.Runtime.TieredCompilation.QuickJitForLoops=false`, and C sets `System.Runtime.TieredCompilation=false`. Only the Host configuration file changes across policies. The detailed mode uses the same instrumented binaries across the three legs.
- `host-policy-package.yml` verifies the normal launcher, actual WPF startup and replacement fixture, and separately verifies a persistent reconnect with an isolated trust store and native IPC. It validates the Host file settings and reader tier for all replacement processes. The alternate Host settings apply in the experimental extraction only.
- `host-policy-warmup.yml` compares precompiling four compact reader diagnostic methods with policy B fixed. `host-policy-timer-warmup.yml` compares one arm of a disposable high-resolution timer with the same policy fixed. Both compile the lab-only path using `DriveBenchHostWarmupExperiment`. A run selects at most one preparation mechanism, and ordinary builds have no test switch.
- `host-policy-evidence.yml` verifies the retained tier events and runs focused control contracts. The existing synthetic unsigned sequence rollover failure has its own investigation record.

## Reading evidence

The Windows jobs retain the Host config and binary hashes, bounded stage histories, filtered ETW, timing and resource summaries. Raw host-wide ETL stays in the ephemeral runner. Pair JIT start and load by process, OS thread and method ID. Method loads include the optimization tier, with `OptimizedTier1OSR` identifying synchronous loop replacement. Background JIT callbacks provide a separate thread population. The published Host has no detailed read/selection sidecar. Its compact record and the Receiver write sidecar serve different roles. With compact recording off, Host percentile bins are unavailable by design and the Receiver write timeline remains available.

Selection and IPC use QPC ticks from one guest clock. JVM timestamps measure sender behavior in their own domain. `thread_etw_ms` sums guest-scheduled intervals. Process CPU samples can be coarser than the scheduler evidence. Host allocation ticks estimate allocation activity where emitted. Each compact distribution row records denominator, p50, p95, p99, p99.9, maximum and threshold count. Bucket bounds are exclusive on the upper side. The 0%, 40% and 75% competitor modes measure actual process CPU share of the guest's capacity. They test scheduling pressure, not a specific game or phone connection.
