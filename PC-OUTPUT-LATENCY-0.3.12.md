# DriveBench PC output latency at 60 Hz

Host 0.3.12 is a Windows x64 candidate for the same Receiver 0.3.11 and Android Preview 0.3.31. Its Windows timer is opt-in for a controlled comparison. The managed wait and 60 Hz remain the defaults.

## Production path and bottleneck

- The UDP reader blocks on the socket and pushes a preallocated 16-slot ingress ring. An admission worker wakes via an AutoResetEvent, takes the receiver gate, and authenticates and validates the original timestamps, sequence and epoch. Acceptance then publishes through the OutputSlot and HostConnection gates.
- HostConnection keeps one current report and its absolute source deadline. Its capacity-one SemaphoreSlim wakes the asynchronous bridge pump, which snapshots the latest state and issues one asynchronous named-pipe write at a time. The receiver writes periodic neutral only when idle. Armed movement is forwarded once for each selected fresh input, and newer movement can replace pending movement.
- The host's asynchronous pipe reader completes a frame read, decodes it, and accepts it into InputLease under the host gate. It wakes one report writer through a capacity-one SemaphoreSlim. The writer gives its neutral barrier priority. Ordinary movement is selected at or after 8 ms from the previous submission start. The writer uses a timed wait for a pending frame under that floor, an original source deadline, or a 40 ms probe when there is no newer frame. Pipe completions, timer wakes and asynchronous continuations can be delayed by Windows or the .NET thread pool.
- The single output writer prepares and submits the Xbox report, then performs XInput readback. Completion status is published only after both operations. Status has its own asynchronous 40 ms writer and receiver reader. The 25 ms supervisor measures the last advancing completion's timestamp, and kills the host after observing a completion age greater than 150 ms. Loss of status delivery, host scheduling, or blocked driver/readback can all make that age grow. A host fault triggers neutral/released recovery. Idle probes still exercise the backend.
- Absolute source expiry is independently checked by the receiver, bridge, and host. The host rechecks the deadline before submitting non-neutral output. Stop, Suspend, epoch changes, disconnect, and recovery still use the existing neutral barriers, pipe closure, and lease rules. The 40 ms packet-age admission policy and 200 ms source hold are unchanged.

Both physical 60 Hz captures were replayed using the same receiver admission timestamp and the successful ViGEm return for each sequence. Each row within a run uses the same set of fully matched frames. Figures are median / P95 / P99 / maximum in ms. This replay is the reference for the same analyzer boundaries. The prior comparison's reported totals differ slightly.

| Stage | First physical run, n=3,747 | Repeat physical run, n=3,422 |
| --- | ---: | ---: |
| Acceptance → pipe write start | 0.156 / 0.317 / 1.525 / 11.214 | 0.160 / 0.404 / 1.900 / 13.711 |
| Pipe write start → host read | 0.256 / 0.576 / 1.498 / 10.105 | 0.262 / 0.625 / 1.514 / 17.633 |
| Acceptance → host read | 0.420 / 0.858 / 3.036 / 12.428 | 0.432 / 1.047 / 4.242 / 17.758 |
| Host read → ViGEm call | 0.054 / 2.805 / 14.108 / 27.476 | 0.054 / 3.813 / 13.403 / 30.344 |
| ViGEm call → successful return | 0.487 / 1.198 / 2.709 / 23.978 | 0.450 / 1.318 / 3.092 / 21.393 |
| Readback and completion after return | 0.052 / 0.138 / 0.304 / 11.177 | 0.052 / 0.129 / 0.292 / 1.123 |
| Acceptance → ViGEm return | 0.972 / 7.739 / 15.305 / 29.631 | 0.975 / 8.529 / 15.320 / 42.763 |

The host-read-to-call interval was the largest of the three non-overlapping stages on 156 of 183 and 154 of 180 matched submissions above 8 ms. In a separate check across consecutive captured host frames, 156 of 157 and 140 of 140 cases with host-read-to-call of at least 8 ms arrived less than 8 ms after the preceding traced submission started. Previous readback was still incomplete at the frame-read timestamp in 8 and 4 cases in those subsets. This identifies short waits behind the spacing floor as the most credible target. These captures lack the exact selection, timer fire, and runnable timestamps, so they cannot isolate Windows timer granularity from continuation scheduling, host-lock work, or other activity. Some separate large delays were in delivery or ViGEm itself.

## Targeted candidate

When enabled with `DRIVEBENCH_PRECISE_OUTPUT_WAIT=1`, the host arms one native high-resolution one-shot timer when a fresh frame is waiting behind the existing 8 ms movement floor. The timer can only signal the existing capacity-one wakeup. The writer rechecks the latest report, neutral barrier, and deadline before selecting an output. The ordinary timed wait still provides fallback. Timer creation requires Windows 10 version 1803 or later. If the timer is unavailable, the host logs that it is using the managed wait. Idle probes, the bridge, application priority, watchdog and submission rate limit retain their existing behavior. There is no busy waiting, extra device writer, or process-wide timer resolution request.

The opt-in v1 CSV adds report selection time, the prior movement floor, previous backend completion, and a cumulative precise wake count in spare HostSubmit fields. The updated analyzer also reads 0.3.11 captures. It reports selection and backend stages separately, plus delay after estimated eligibility. The count verifies that precise wakes happened during a capture, while it cannot attribute every individual selection to a particular wake.

## Validation

- Self-contained win-x64 Host and Receiver publishes passed with locked dependencies. The release reuses the exact Receiver 0.3.11 binary and runtime from the prior Windows package and replaces the host executable and its matching files. Android and receiver production source were verified byte-identical.
- All 21 Core checks, the production output-loop suite, the focused authenticated rate/expiry/recovery loopback and the trace loopback passed. Five analyzer tests passed. Output-loop checks cover approximately 60 Hz, alternating pedals with steering, idle activation, rapid burst coalescing, same-epoch neutral release, Stop/new epoch, expiry in silence and stalled readback.
- The full network run passed 114 checks before the already-reproduced Linux 120–150 ms hold assertion. In a separate continuation with only that assertion made nonfatal, all 148 other checks passed, including authenticated Stop and Suspend, source expiry and fresh recovery, TLS EOF, watchdog status cessation, and released host replacement. No production network code or canonical test assertion changed.
- Native timer creation and Windows/ViGEm A/B require Windows. The Linux sandbox disallows AF_UNIX, so the packaged named-pipe process could not be run locally. The portable output-loop and TCP duplex exercises were run, and the unsupported-platform timer fallback passed. To exercise the native timer and output-loop checks on Windows with the repo's .NET SDK, run `dotnet run --project tests/DriveBench.Integration -c Release -- --precise-output-loop`.

## Automated timing comparison

A Linux TCP-loopback harness used the real HostConnection bridge and each version's OutputLoop. It injected simulated accepted inputs at roughly 60 Hz with short 4 ms pairs and compensating gaps, alternating steering and pedals. It used the production tracing format and a no-op backend. Both variants submitted 362 reports including neutral, and 359 of 360 generated inputs per run matched a submission. The four short runs were ordered baseline, candidate, candidate, baseline. Each column pools 718 matched frames. Results are median / P95 / P99 / maximum in ms.

| Stage | 0.3.11 Linux baseline | 0.3.12 Linux managed fallback |
| --- | ---: | ---: |
| Simulated acceptance → host read | 0.095 / 0.211 / 0.768 / 5.665 | 0.092 / 0.209 / 0.403 / 5.289 |
| Host read → backend call | 0.014 / 4.232 / 7.433 / 8.499 | 0.013 / 4.250 / 7.582 / 8.454 |
| Host read → report selection | unavailable | 0.013 / 4.250 / 7.582 / 8.453 |
| Report selection → backend return | unavailable | 0.000 / 0.004 / 0.011 / 0.133 |
| Simulated acceptance → backend return | 0.123 / 4.350 / 7.541 / 8.570 | 0.120 / 4.341 / 7.676 / 8.533 |

Combined harness CPU was 9.20–9.85% of one Linux logical core with the old host and 9.38–9.76% with the candidate fallback. These short runs measured the harness with tracing enabled. The Windows precise branch, driver cost, PC CPU and physical latency are unmeasured by this comparison.

## Next physical capture

Use the bundled `LATENCY-CAPTURE.md` section **Compare the short Windows movement wait at 60 Hz**. Start both arms from this same Windows package. Alternate managed and precise launches for three pairs. Keep Android 0.3.31 at 60 Hz. Use matching 30-second driving workloads after the session is armed and settled, save the three matching CSVs and connection/watchdog logs, and repeat with tracing disabled for CPU. Review the precise timer wake count and coverage before interpreting the P95/P99. Do not promote the experiment based on the Linux timing comparison.
