# Native USB consolidation · 0.4.0

Use the Rust Receiver and separate Rust Controller Host for experimental features. Close dedicated Windows latency work. Keep the independent managed implementation available separately. The physical evidence predates the recorder corrections and two-contact rendering change below.

## Physical evidence

Two USB sessions on the 47a4ce3-based working build with the local startup fixes, Android Touch and the 500 Hz change-aware sender. Both Windows reports identify native processes and private pipes. The Host recorded real, matched XInput output. This measures Android event time to corresponding verified software output, excluding touchscreen acquisition and game or display processing.

The official DB-11 precision analyzer on experiment/db11-precision uses quantized changes, first corresponding sends, bridge sequence and verified output. The historical Rust HostSubmit A held selection time. For those recordings only, check adjacent pairs for identical session, pipe and sequence and require submit A to equal completion D before copying completion A into submit A in memory. Preserve the original ZIPs. The corrected exporter needs no adjustment.

First 65 seconds from first armed admission, in milliseconds. Midpoints use the causal 500 ppm clock model with clock exchanges and matched socket arrivals. Bounds reflect unknown path asymmetry and timestamp uncertainty, not statistical confidence intervals.

| Cockpit | Matched touches | Median lower / midpoint / upper | P95 / P99 midpoint | Max midpoint | Windows median / P99 |
|---|---:|---:|---:|---:|---:|
| Racing | 22,922 | 2.072 / 2.847 / 3.663 | 4.146 / 4.422 | 13.103 | 0.405 / 0.577 |
| Simulation | 25,852 | 2.038 / 2.809 / 3.612 | 4.105 / 4.404 | 16.224 | 0.383 / 0.587 |

About 2.8 ms is a midpoint estimate. A constant-skew sensitivity fit gave 2.870 and 2.809 ms. Never use an offline clock fit for admission. An optimistic subtraction of observed publication waiting alone left approximately 2.49 and 2.45 ms. A 2 ms target has no demonstrated low-risk implementation.

The shorter optimized C# recording limits the shared comparison to 41 seconds. Windows medians were 0.559 ms managed, 0.406 Racing and 0.382 Simulation. Submission medians for changed inputs were 0.183, 0.136 and 0.138 ms. Fresh interval P99 was slightly higher on Rust at 3.126 and 3.124 versus 3.069 ms. Across retained Rust details the largest submission brackets were 1.476 and 1.376 ms. No equivalent of the earlier managed 18–46 ms submission events appeared. Workloads, runtimes and capture overhead differed. The recordings cannot isolate event reuse or establish Windows CPU savings.

Racing recorded eight A holds and releases. Simulation recorded four shoulder holds and releases and one A pulse with timed release. Each recording skipped one Host status ordinal outside the exceptional gaps. Neither showed an active UDP sequence hole in the retained prefix. Detailed Windows coverage ended at 75.21 and 100.37 seconds, Android publication coverage at approximately 73.84 and 72.10 seconds from first send. Simulation's later driving and final neutral cannot be assessed. Superseded publications and missing observations are excluded from latency estimates.

## Android audit

Use prior effective deadline and started nanoTime in the same domain. For each late start project the lateness back from the immediately sampled elapsedRealtime wake stamp. Count callback entries inside that interval with 50 µs trimmed from both ends. This is approximate because those clock reads are sequential.

- Ten of thirteen fresh gaps above 5 ms coincided with sender lateness of 3.399–9.431 ms. One to six touch callbacks occurred inside each estimated delay. The single-threaded sender rechecks its monotonic deadline after LockSupport parking and coalesces change notifications. Late starts can include timer overshoot, preemption, CPU idle exit or ART suspension. A process-wide pause covering each entire delay is inconsistent with the callback evidence.
- Racing UDP 5865 and Simulation UDP 48594 spent 2.735 and 2.166 ms between selection and encoding. The interval includes SessionCoordinator.planInto under its shared gate, freshness and digital checks, and scheduling. It cannot isolate contention. Simulation Host 38658 instead spent 2.615 ms on Windows including 1.063 ms in ingress.
- The largest touch estimates included 11.045 and 14.063 ms before callback entry. Across eight retained callback deliveries above 10 ms the sender entered the socket five to seven times during each interval. Moving the sender to native code would not address that delivery path. Touch already requests unbuffered dispatch after initial publication. History counts were zero and two on matched observations. UI dispatch, upstream event timing and runtime activity remain inseparable without scheduling data.
- Keep Kotlin, ordinary priority, 800 µs bounded advance, 1 ms minimum after completion and existing heartbeat. Reuse packets, encoders and the send plan. Avoid changing the admission lock or moving rendering state across ownership boundaries. An immutable two-contact list eliminates the ArrayList backing array for changed two-thumb render snapshots. Unchanged state still reuses the previous snapshot. No measured latency, battery or thermal gain is claimed.

## Verification and deployment

Prepared synthetic tests cover authenticated input, latest-state handling, V5 digital state, Host selection and bounded recording with zero heap allocations in 1,000 iterations. The fixture excludes OS calls, driver activity, TLS JSON and initialization. Dry child termination tests exercise bounded retries, exhaustion, fresh proof and rearm. Cross-compilation cannot verify driver cleanup, Windows CPU measurements or every transient readback failure.

Keep Native Event, immediate injection, one reusable ViGEm event per target, continuous verification, absolute deadlines and the independent watchdog. Keep controller setup and recording buffers before driving. The principal deployment risks are driver availability, delayed slot assignment, stale devices after blocked kernel calls, dependency maintenance and fail-closed behavior during transient XInput loss. Next work should focus on product features, customization and reliable deployment. See the [recorder contract](../native/README.md#optional-db-11-packet-timing).
