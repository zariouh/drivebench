# DriveBench idle output investigation

**Windows candidate:** Receiver 0.3.14 and Host 0.3.15. Use the installed Android Preview 0.3.31 at 60 Hz for the follow-up driving test.

The 11 November 2026 Windows logs show actual loss of output progress after all three hosts reached Output ready. In each case the last submission start had a matching return, followed by readback and shared publication. No later submission start was recorded. All three used Managed Wait with zero UDP packets and no phone session. The old reverse-pipe status writer was inactive.

| PID | Last submit started | Last submit returned | Last readback / completed status | Last input frame read |
| --- | ---: | ---: | ---: | ---: |
| 5884 | 174.9 ms | 174.8 ms | 174.5 ms | 30.6 ms |
| 3376 | 165.4 ms | 165.3 ms | 165.3 ms | 138.4 ms |
| 2964 | 182.5 ms | 179.5 ms | 178.9 ms | 30.4 ms |

Ages are relative to each watchdog decision. The last submit durations were about 0.1, 0.1 and 3.0 ms. The gap began after the last successful backend call and before a later submit was recorded. The logs localize the stall to that interval. They do not identify a precise Windows wait or scheduling event within it. The frame-read marker was written before Decode and Accept, so even a recent read cannot establish that the reader acquired the output lock.

[Receiver log](https://chatgpt.com/library?file_id=libfile_0eb590969b188191ae1fff9f2ce0b1fe&account_id=personal) · [Host log](https://chatgpt.com/library?file_id=libfile_ffdf5ec9185c819180df69595cb5e30c&account_id=personal)

## Code path and reproduction

The receiver pump writes a neutral frame about every 16 ms while idle. After the initial neutral epoch transition, another accepted neutral frame in the same epoch does not signal the writer. That is intentional coalescing. The idle writer schedules the next probe for 40 ms after the last completed readback. It requests at most a 40 ms timeout from `SemaphoreSlim.WaitAsync`. Its lock covers state selection and the completed status update. The wait, ViGEm Submit, XInput readback and shared publication are all outside that lock. The producer and consumer check the wake under the same gate, and a timed probe does not require any input signal. There is no programmed 165–179 ms idle wait or evidence of an input event that should have signaled and was lost.

The bounded timeout request still depends on .NET timer dispatch and scheduling the async continuation. If the timer work or the continuation is delayed, the writer cannot reach its next probe while a different reader continuation can make progress. This dependency is present in the actual 0.3.14 source. For the controlled test, a fresh process limits the managed pool to one worker, blocks it, and feeds valid same-epoch neutral frames from an independent test thread. With the original output loop, three cold runs each processed 15 frames but completed only the first report. Completion ages reached 236.4, 228.7 and 228.9 ms. This reproduces the observed pattern through a specific source dependency. The test does not identify which Windows scheduler or runtime event delayed the physical hosts.

[.NET SemaphoreSlim timeout path](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/Threading/SemaphoreSlim.cs#L777) · [.NET timer dispatch](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Private.CoreLib/src/System/Threading/Timer.cs#L268)

## Changes

- `DriveBench.Host/OutputLoop.cs` runs the existing single writer on a dedicated, normal-priority thread. A synchronous wait races cancellation, an auto-reset input/epoch event, and the existing absolute deadline. It recomputes the remaining interval before waiting. Same-epoch idle frames still coalesce, probes remain 40 ms apart by design, and movement still has the 8 ms pacing floor. Disconnect wakes the writer. The output loop blocks when idle and does not spin for the deadline.
- `DriveBench.Host/MovementWakeTimer.cs` includes the optional high-resolution Windows timer directly in the same wait for paced movement. Its managed callback is removed. The ordinary bounded timeout covers timer setup failure. Idle probes use the same managed-timeout path in both modes.
- `DriveBench.Core/HostProgressTrace.cs` and `DriveBench.Host/Program.cs` extend the opt-in shared trace. It stores the latest iteration start, previous iteration gap, gate acquisition, requested wait duration and purpose, wait entry and return, wake reason, Windows thread ID, and post-Accept frame time. The writer keeps fixed-size markers with no per-iteration file logging. Marker reads are independent and may straddle a concurrent update. The trace is disabled unless `DRIVEBENCH_WATCHDOG_TRACE=1` is inherited. The diagnostic map is versioned separately from the completed-status map.
- The Windows project versions and receiver version advertisement identify the matched pair. `HostConnection`, the completed-status payload, ViGEm backend, wire format, Android production code, 150 ms watchdog, 40 ms packet-age policy, 200 ms maximum source hold, epoch fencing, Stop/Suspend and manual Resume logic retain their original implementation.

## Verification

| Check | Result |
| --- | --- |
| 12 fresh test processes with the pool blocked and no phone | Six neutral submissions and 15 neutral reads per run. Worst sampled completion age 38.7 ms. The writer also applied fresh movement, expired to neutral at the existing deadline, rejected a stale epoch, accepted a new neutral epoch, and shut down while the worker was still blocked. |
| Idle probe with backend Submit held pending | Actual supervisor tripped at 150.6 and 150.9 ms while the input reader continued. Separate Submit and readback stall regressions passed. |
| Startup, idle, 60 Hz, blocked input, expiration, Stop and reconnects | Production output-loop/shared-status suite passed, including 20 authenticated reconnects with explicit Resume and neutral acknowledgment. Existing 120-cycle lifecycle suite and 300 watchdog/epoch ordering cases passed. |
| Core, trace and Windows builds | All 21 Core checks and authenticated traced loopback passed. Both self-contained Windows x64 builds published using locked dependencies. |
| Full Linux network suite | Baseline and candidate each passed 114 checks, then failed at the existing 120–150 ms hold assertion. That assertion remains intact. |

The cold-start and driver stall tests ran on Linux with simulated output. Linux exercised the managed fallback when Precise Wait was requested. The Windows packages were built but native Windows named pipes, the high-resolution timer and ViGEm still require device validation.

In two short Linux trials per condition, 180 out of 180 approximately 60 Hz frames reached the simulated backend. Median/P95 host acceptance to Submit was 0.064–0.071/0.199–0.264 ms on the baseline, 0.055–0.059/0.117–0.126 ms on the candidate, and 0.052–0.053/0.123–0.174 ms on the candidate with trace enabled. The worst individual sample with tracing was 10.079 ms, compared with 4.266 ms without. These short trials cannot isolate trace tail overhead from scheduler variance or predict Windows latency. Leave tracing off for ordinary driving.

To rerun the focused tests from the source on Windows with the pinned .NET SDK:

```powershell
dotnet run --project tests/DriveBench.NetworkTests -c Release -- --idle-output
dotnet run --project tests/DriveBench.NetworkTests -c Release -- --status-delivery
```

## Physical Windows validation

1. Close all DriveBench receiver windows and extract the full candidate ZIP into a new folder. Keep the controller phone disconnected. Open PowerShell in the candidate folder and launch in **Managed Wait** with the trace enabled:

   ```powershell
   Remove-Item Env:DRIVEBENCH_PRECISE_OUTPUT_WAIT -ErrorAction SilentlyContinue
   $env:DRIVEBENCH_WATCHDOG_TRACE = '1'
   Start-Process .\DriveBench.Receiver.exe
   Remove-Item Env:DRIVEBENCH_WATCHDOG_TRACE
   ```

2. Click **Start receiver**. Check the newest `%LOCALAPPDATA%\DriveBench\host.log` line for `movement-wait=managed`, `watchdog-trace=True` and `shared-status=True`. The receiver timing log should show `Output ready` with `completion-source=shared-report`. Let the first run idle for two minutes. Fully exit and repeat nine times, leaving each run idle for at least 30 seconds. Count launches and any automatic replacements, including silent ones in the log.
3. If a restart occurs, copy Desktop `DriveBench-receiver-timing.log` and `%LOCALAPPDATA%\DriveBench\host.log` before restarting the receiver. Record the launch number and local clock time. `host-wait-start-age-ms` newer than `host-wait-return-age-ms` indicates a wait in progress. The requested timeout describes the latest wait and the last wake describes the latest completed wait. Compare the iteration and gate ages for lock entry, the submit start/return ages for backend work, and readback versus publication for completion. `host-frame-processed-age-ms` indicates the reader returned from Accept. If it repeats, record a short **CPU usage** trace in Windows Performance Recorder around Start receiver. In Windows Performance Analyzer, use **CPU Usage (Precise)** and `output-pid` / `host-output-thread-id` to distinguish time waiting from time runnable but unscheduled. [Microsoft CPU analysis guide](https://learn.microsoft.com/en-us/windows-hardware/test/wpt/cpu-analysis)
4. On a separate launch, set `$env:DRIVEBENCH_PRECISE_OUTPUT_WAIT = '1'` before `Start-Process` and repeat three idle runs. Confirm `movement-wait=precise`. After idle tests pass, connect the phone at 60 Hz, confirm controls remain neutral until manual Resume, drive briefly, tap Stop, and reconnect once in each wait mode.
