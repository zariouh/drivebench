# DB-11 diagnostic milestone

Use Candidate B, with DriveBenchInjection=B across Core, Transport, Host and Receiver and the normal compact configuration. Android requires drivebenchDb11=true and the DB-44 signed non-debuggable previewRelease variant with the full existing phase flags. Neither option is set for normal production. Keep the production launcher, executable names, controller driver and process boundaries. There is no new packet or IPC format on the driving path.

## Preparation for later packaging

For a full capture, place the Windows x64 output of the separate DriveBench.Trace project, including TraceEvent 3.2.8 and its dependencies, in the trace subdirectory beside DriveBench.Receiver.exe and DriveBench.Host.exe. Supply three copies of the same binaries. The following empty marker files are packaging choices beside the Receiver. No command line is required on the test PC.

| Variant | Marker | Added work |
|---|---|---|
| Off | DB11-OFF | DB-11 precision recording only |
| Counters | neither | Per-process counter timer, slow socket waits and USB checks |
| Kernel | DB11-KERNEL | Counters plus an automatic elevated helper during recording |

Off takes precedence. All variants collect the same changed-input evidence. Start with one Kernel recording for attribution. Add matched Off and Counters runs only for overhead comparisons. The unprivileged Receiver initiates one helper at Host creation in recording mode. Allow the helper UAC prompt under the same account on Windows 10/11. A different admin account, denial, missing dependencies, restricted ETW or resource limits can prevent collection. The new private-name real-time session refuses to replace another session. No raw ETL is written. Numeric events and a bounded CLR symbol table cross the random, current-user control pipe. The helper checks the server PID and both executable paths. It has no export path or privileged file-writing command.

## Presentation and first-use comparison

Prepare two folders with identical Candidate B binaries, the matching helper and DB11-KERNEL. Add an empty DB11-FROZEN file beside the Receiver executable in the second folder only. Recording mode reads it once. Both modes poll the same preview mailbox and show changes in availability and verification. Frozen holds just the instruments and Menu display at a labeled static state. Keep the window visible on Connection for both runs. Minimizing or hiding that page already stops the preview timer.

Use the physical steps below once per folder with a fresh process. Drive for 46 seconds in each. Begin steering at the same time, sweep both ways continuously, alternate pedals and operate the handbrake twice. Check db11-preview before comparing the first 45 seconds. Compare WPF thread byte deltas per sampled second, GC suspension intervals, admission JIT, drops, completion gaps, matched latency, CPU and readback. A difference in two runs is directional evidence only.

ETW kind 15 records the sampled CLR type ID, WPF thread and allocation interval amount. Kind 9 adds the JIT method ID in its last field. db11-symbol resolves up to 512 type or method names of up to 256 characters including metadata tokens for methods. Zero is unresolved. Only Receiver allocation samples from the registered WPF thread after activation notification are retained. The provider still generates ticks for both filtered processes. Dispatcher scopes identify label panel measurement, arrangement and meter drawing. Allocation ticks sample objects, not every allocation. Do not assign the whole interval to the named type, infer a call stack or sum nested scopes. JIT starts do not establish compilation duration.

IngressDrop retains the first 64 full-queue observations per worker with unverified header hints, receive time, producer and consumer positions, cumulative drops and datagram size. Use IngressTotals for the full count. The pre-bind preparation calls RuntimeHelpers.PrepareMethod only. It does not run a packet or modify the 16-slot queue.

## Physical run

1. Keep the cable, USB tethering, PC workload, power mode and 500 Hz Racing Touch settings fixed. Leave the phone disconnected. Open DriveBench.exe, choose Help & diagnostics → Start recording and allow the restart. For Kernel, approve the helper promptly. Connect within a minute.
2. On Android in Advanced & Diagnostics, choose Start latency capture before driving. Connect over USB and drive for about 46 seconds from automatic activation. Sweep steering, hold a pedal, reverse direction and press and release the handbrake. Keep hands moving during seconds 3–6. Avoid overlays during that interval.
3. Stop latency capture and Export latency trace on Android. Stop and save on Windows. Keep the Android CSV and DB11.zip from the recording folder together for each run. Keep the original CSVs if export is incomplete. Use one connection and one Host per run. A short early disconnect is a separate cleanup check.
4. Compare repeated matched runs. Check coverage, event loss, armed duration, verified changes, CPU, gaps and readback failures before interpreting differences. Kernel tracing may itself affect the stalls. A trace with no UDP indications, loss, overwrite or missing workers cannot establish absence of packet arrival.

## Offline review

Run `python tools/latency/precision.py DB11.zip android.csv` on the analysis machine. Omit the phone path for interruption analysis alone. Python 3.10+ suffices. The analyzer checks policy, identities and lane sizes. It reports selected incidents, including overlaps with clock ticks and USB checks, counter brackets, worker switch-out/in and observed ready delay, CLR events, DPC/ISR and filtered UDP indications. The first 60 incidents are expanded. Full-session compact histograms remain in the CSVs. Treat missing or incomplete observations as unknown. The earlier injection.py remains the strict analyzer for complete original pairs.

### Clocks and changed input

All PC workers and the helper use QPC in a common microsecond domain. Android elapsed timestamps use microseconds except for raw MotionEvent time, callback entry, clock bridge endpoints and event quantum, which use nanoseconds. API 34+ exposes nanoseconds. Timestamp resolution does not establish touchscreen accuracy. On older APIs the event covers one millisecond. An elapsedRealtimeNanos pair brackets a monotonic uptime read. Conversion assumes no suspend between event and callback. The conservative +1 ms age rule remains exclusively on the original path. Raw history count records batching, not separately published movements.

Each authenticated TLS exchange contributes PC1 − phone2 as a lower bound at phone2 and PC4 − phone3 as an upper bound at phone3. A matching socket call contributes a further upper bound at call entry. The offline solver propagates constraints in both directions with an assumed 500 ppm drift ceiling and a 2 µs rounding allowance. Inconsistent cones invalidate the estimate. The low-delay decile midpoint slope is a sensitivity check only. Persistent directional asymmetry can move the true result anywhere in the envelope. Compare median lower and upper bounds to 2 ms. The midpoint alone cannot establish the target.

A publication joins a send by local ID and snapshot stamp. Session, packet number, send stamp, reconstructed snapshot stamp, epoch continuity, quantized controller axes, pipe, controller sequence, paired submission and XInput match must agree. Repeated packets keep the first observed changed tuple. The analyzer separately counts repeated verified reports, missing sends, candidate replacements and unlinked changes. A republished tuple is traced back only within the preceding send interval. Axis counts describe changed channels on a matched tuple. Digital evidence links same-frame admitted begins, pulses and cancellations to verified mask edges where possible. It cannot establish the physical source of every button edge or attribute independent causal times to axes merged into one tuple. Never add marginal percentiles or nested brackets.

### Bounds and overhead

- 49,152 slots each for publication, send and pacing on Android use approximately 12.6 MiB of primitive storage. Timestamps, quantization and slot commits add work only during diagnostic capture. Export formats rows after stop.
- Each PC process has 131,072 prefix entries and 8,192 reserve entries. Gaps ≥5 ms and selected slow brackets ≥2 ms retain the preceding timestamp and paired Phone or HostSubmit evidence where applicable. Slow reads and bridge writes retain join keys. Late sync and ingress rows also use this reserve. Prefix and reserve have separate attempted and saved totals. Selected tail events never enter ordinary percentiles. On Windows, a Receiver-owned pagefile mapping holds committed Host rows independently of shutdown. The Receiver formats them after retirement. Four maps per recording are supported. If mapping creation fails or the limit is exceeded the legacy CSV fallback can still exceed the unchanged Host shutdown budget.
- Counter snapshots every 20 ms retain the last 3,072 samples, including pre-activation context. Process-wide GC pauses, collections, monitor contentions and JIT deltas bracket possible activity. Timer delays and counter deltas cannot prove cause. The Receiver stops on first disconnect, shutdown or about 45 seconds after the first admitted armed input. The Host also observes the stop event and has its own armed deadline.
- The optional ETW session requests 8 MiB of buffering and retains up to 319,488 numeric events across separate pre-activation, CLR, UDP, interrupt and two scheduler lanes. System scheduler, network and interrupt events incur system-wide processing even though retained thread events are limited to the WPF dispatcher and registered dedicated workers at activation, receive metadata to the active port pair, and interrupts to ≥100 µs. CLR events request a two-process filter. No stack walks, CPU sampling, payloads or unrelated process names are exported. UDP metadata begins after activation notification. A kernel indication is neither hardware arrival nor a packet-sequence match. The helper has a 120 s pre-arm ceiling, a 46 s armed failsafe and pipe-closure cleanup. Loss, overwritten counts, runtime-provider status and helper CPU through capture are reported separately. Process CPU excludes export work in the primary CSV counters. Estimate observer effect physically from matched variants.

## Allocation attribution and reliability

The first Kernel run should last about 46 seconds of driving with the Receiver visible. Keep the same phone and 500 Hz USB setup. Stop normally. Send DB11.zip and the Android latency CSV. The helper requires no interactive control after UAC. The offline analyzer verifies SHA-256 and sizes against integrity.json and identifies partial evidence. Unknown attempted counts are recorded as -1. A partial recording can establish observed events only. Do not infer failure or absence from a missing end.

The Receiver samples dedicated worker allocation deltas every 32 iterations. Dispatcher, TLS parsing, encoding, control processing, watchdog and USB scopes record synchronous bytes and native thread IDs. Async continuations can move between threads. The nested recording sample is one in 64 network sequences. Do not sum nested and enclosing scopes. The last incomplete interval, framework activity outside scopes and allocations in asynchronous I/O are not attributed. Heap observations use the most recent completed GC index and can miss intermediate collections. Nonfragmented heap bytes are an approximation. The sampled counters and helper incur overhead.

ETW kind 14 adds process, GC index, depth and numeric CLR reason. Kinds 7 and 8 bound runtime suspension through restart. The analyzer associates the initiating thread, overlapping scopes and the preceding 100 ms of observed allocation. This does not identify a specific triggering object. Only pre-activation data rolls. Later traffic cannot evict the first eight seconds. Check per-lane attempted/saved counts for saturation, and allow for notification lag before worker filtering begins.

Android db11-pace joins on session and sequence. Deadline and actual loop start are monotonic nanoseconds. Callback entry, socket return and final callback sample are elapsed microseconds. The final sample precedes the diagnostic append and callback return. The residual wait estimate includes that unobserved work. The offline constant-skew sensitivity model intersects all causal half-planes for offset and drift within ±500 ppm. If infeasible, only the original varying-drift envelope is reported. No estimator feeds back into either application.

## Cached live preview and IPC writer

Use one Kernel recording with Live preview, USB 500 Hz and the existing Android app. Keep Connection visible during 46 seconds of continuous movement, including pedal reversals and two handbrake holds. Let automatic tracing finish before opening diagnostics. Compare the first 45 seconds with the prior Live and Frozen recordings. For a minimized check use a second fresh process, minimize before connecting and restore after 46 seconds. Verify that controller output continues while preview scopes disappear. Export the paired Android CSV and DB11.zip.

The window prepares native WPF percentage drawings before connection and refreshes them on DPI, color, text scale or culture changes. Label measurement records label-cached or label-native. Native text remains the fallback for constrained width, automation listeners or unavailable drawings. Compare the WPF allocation delta over the same sampled duration. A compact drawing cache does not remove every dispatcher allocation.

The bounded db11-ipc lane records kind, start and end in Windows monotonic microseconds, network sequence where available, and detail. Release, pending and raced describe semaphore requests. Signaled and timeout bracket completed waits with timeout milliseconds. Select brackets mailbox inspection including gate acquisition and identifies a candidate Host sequence. Check Bridge to establish an actual write. Signals may coalesce. A wait can include time ready but unscheduled. Check attempted and saved counts and event loss before attributing a gap.

After eight seconds the extended helper omits blocked intervals under 3 ms with a confirmed ready delay below 250 µs, except for tracked GC switches. Compare ordinary scheduler percentiles only within the first eight seconds. Otherwise the helper keeps complete off-CPU intervals of at least 250 microseconds when both switches are observed. The offline report lists intervals from 500 microseconds. Switch-in detail packs successor category in bits 0–3, successor and outgoing priorities in bits 4–9 and 10–15 and preceding suppressed pairs in bits 16–30 (saturating). The successor is the thread scheduled immediately on that CPU at switch-out. It cannot explain all competing work across CPUs. Unknown ready times remain unknown. No process names or unrelated thread identifiers are recorded.

## Candidate B writer and GC comparison

Use two copies of the same Candidate B Kernel folder. Leave the first unchanged and add an empty DB11-EVENT file beside DriveBench.Receiver.exe in the second. Keep DB11-KERNEL in both. Use the physical steps above with the Receiver minimized before connection, a fresh process per run, and the same 46 seconds of driving. Save each DB11.zip and matching phone CSV separately. Check db11-wake for semaphore then event. Async means the dedicated Windows writer was unavailable and the run is unsuitable. Do not change markers during a run.

The event is a single auto-reset signal. Repeated sets while signaled collapse. Both variants recheck the same mailbox after waking. A set row records an API call, even when a signal was already pending. Compare request-to-return estimates with call duration, overlapping ready delays, mailbox selections and verified fresh gaps. Pending signals can precede a wait, so the first request inside a wait is only a proxy. ETW -4 counts observed writer switch-outs, Ready switch-outs and Ready reason 33 before short-pair filtering during the active trace. Reason 33 indicates yielding without identifying a managed caller. Check loss, coverage and worker registration first.

db11-phase records checkpoint, time, approximate process allocation, process CPU microseconds and Gen0 count. The checkpoints are trace prepared, first TCP accept, first armed admission and timer finalization. Startup through checkpoint zero includes db11-prepared, a synchronous thread allocation delta for compact and precision recorder construction. Do not add it again. First accept can precede successful authentication. CPU includes other Receiver threads. Check for missing checkpoints, early disconnect and idle time. Compare within the same recording configuration.

db11-gc records observed collection index, promoted bytes, total pause microseconds, concurrent and compacted flags. db11-generation records index, heap number and nonfragmented bytes before and after, including large and pinned heaps. Post-GC occupancy includes older objects. It does not identify object lifetimes. ETW 16 and 17 mark suspension completion and restart initiation. GC start to stop is elapsed time, including waits. The helper follows the Receiver CLR event thread during a blocking collection, including short switch pairs. Additional parallel workers and background GC execution may be unobserved. No stacks, allocation census or exact CPU attribution are implied.

The 45-second format declares db11-duration in microseconds. Older captures default to 15 seconds. The IPC lane holds 73,728 records, including roughly three records per nominal update. If the late scheduler lane reaches 75% capacity, sub-3 ms blocked pairs without ReadyThread evidence are also suppressed outside GC. ETW -2 field B counts these additional omissions. Check lane counts and provider loss before attributing gaps. The offline RX burst table groups contiguous accepted sequences with inter-arrival gaps below 1 ms after a gap of at least 5 ms. Phone stamps precede socket submission and cannot locate buffering by themselves.

db11-cost records the setup or helper drain bracket, monotonic start and end in microseconds, setup thread allocation or ETW payload bytes, then process collection count deltas for generations 0–2 and cumulative pause delta in microseconds. A concurrent collection may cross bracket boundaries. The drain includes pipe transfer and symbol reading after capture. Its duration is not driving-thread blockage.

## Receiver storage and backend boundaries

The numeric prefix and IPC samples use process-private anonymous mappings touched during recorder construction. The db11-buffer rows give mapped capacity by lane. Zero indicates managed fallback. Count mapped bytes separately from managed setup allocations. Pipe references and single-byte IPC type codes publish completed rows after their numeric data is written. The Host handoff and the exceptional reserve keep their existing formats and capacities.

With ViGEm recording enabled, HostSubmit.G and HostCompleted.G contain monotonic microseconds immediately before and after the managed SubmitReport call. Both are zero in older captures and dry runs. The analyzer separates preparation, call wall time, return bookkeeping, readback preparation and XInput observation. Off-CPU intervals overlap those brackets. Do not add them to elapsed times or interpret the call wall time as exclusive kernel execution. Missing or filtered switches cannot establish continuous execution.

### Android sender A/B at 500 Hz

Use the same non-debuggable DB-11 previewRelease configuration twice. Set
`-PdrivebenchChangeAware=false` for A and `-PdrivebenchChangeAware=true` for B.
Check the phone CSV's db11-sender row. Both runs use Windows B immediate with
DB11-EVENT and DB11-KERNEL, recording enabled, and live visualization minimized.

B advances one 2 ms slot by up to 800 µs. Movement arriving before eligibility
stays in the latest snapshot until the heartbeat or a newer eligible change.
Digital edges and input withdrawal can request the earliest legal slot. An
advance can lengthen the next heartbeat interval to 2.8 ms before work and
scheduling delays. A late attempt starts a fresh period without a catch-up loop.

Restart the Receiver for each run. Start phone recording before connection.
Drive for 46 seconds over USB using Touch. Repeat the same 30 seconds of
continuous steering and pedal sweeps, 10 seconds of handbrake slides and
direct presses with releases, then 6 seconds of steady input. Export the
matching Android CSV and DB11.zip for each run. Check coverage and session
identity before comparing with tools/latency/precision.py.

The pace deadline is the effective requested wake time. Sender CPU samples
record session, sequence, elapsed microseconds and cumulative thread CPU
nanoseconds every 256 sends. CPU excludes the publishing thread. Cadence uses
consecutive socket returns. Check P95 and P99 gap variation, fresh output gaps,
omissions, digital releases, clock bounds and GC alongside median latency.

### Final offline review of the 500 Hz sender experiment

Both captures used Windows immediate injection and Native Event. On verified
changed steering tuples, the median Android event-to-socket-entry interval
was 1.244–1.247 ms fixed and 0.658–0.661 ms change-aware. These bounds use
the phone clock only. They exclude screen sensing before the event and the
socket call itself. The separate event-to-XInput midpoint estimates were
3.531 and 3.045 ms. Keep the causal 500 ppm analysis as the primary result.

For sensitivity, fitting one affine clock across both sessions with all raw
exchanges and accepted matched send/receive pairs gives a feasible skew of
−50.12 to −31.77 ppm. Median intervals change from 2.954–4.054 and
2.485–3.626 ms under separate affine fits to 2.955–4.054 and 2.485–3.609 ms.
This requires uninterrupted clocks and constant relative frequency across
the gap. Neither assumption is guaranteed. Never reuse the fit for admission.

In four offline traces (the two sender captures and the earlier two 45 s
experiment captures), model each quantized movement change at publication
completion, use recorded sender work and wake lateness in order, and select
the latest publication at each simulated wake. Trim 2 s at the start and
1 s at the end. Cutting the early window from 800 to 700 µs reduced modeled
P95 absolute sender interval deviation from 637–698 to 538–592 µs but raised
median waiting from 76–89 to 784–792 µs. This model omits digital signals
and cannot predict the phone scheduler's response to a different wake policy.
Keep the measured 800 µs configuration.

In the first 8 s, each retained output switch-in stores the number of short
off-CPU intervals omitted since the preceding retained pair. The analyzer
reports the surrounding interval from the previous switch-in to the current
switch-out. Overlapping calls can share one count. Never sum repeated windows
or assign the entire count to a call. Host sequences 1888 and 965 had 1,738
and 589 filtered intervals in windows of 53.078 and 18.921 ms around calls
lasting 46.534 and 18.543 ms. The bundled ViGEm client creates an event,
issues DeviceIoControl, waits for overlapped completion and closes the handle.
The recordings cannot separate those costs, scheduling and kernel execution.

Both late Gen 0 suspensions started on the WPF thread, 32.480 and 13.908 ms
after the first preview scope. The next preview sample showed about 440 kB
of additional cumulative thread allocation in each case. This includes work
outside preview callbacks and spans the GC. The first preview is a proxy for
restoration. No recorded event identifies the specific triggering allocation.
