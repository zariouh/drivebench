# DriveBench 0.3.25 Admission Diagnostic Preview

This experimental Windows x64 Receiver adds an opt-in recorder for admission stalls. The source baseline is `ec6e0a7263ae49f5f2637d6ed0c5d310c880241b` (Receiver 0.3.24, Host 0.3.20, including the verified mDNS target fix). Pair the existing Android app as usual. The validated 0.3.24 folder is the rollback point. Close this Receiver before reopening 0.3.24.

## Capture during ordinary driving

1. Extract the complete preview ZIP into a separate short path such as `D:\DriveBench-Diagnostic`. Close your usual Receiver first. Open PowerShell in the preview folder.
2. Launch with admission recording enabled.

   ```powershell
   $env:DRIVEBENCH_ADMISSION_TRACE = '1'
   Start-Process .\DriveBench.Receiver.exe
   Remove-Item Env:DRIVEBENCH_ADMISSION_TRACE
   ```

3. Verify the title says **Admission diagnostics**. Connect and Resume as usual at 60 Hz. Drive normally. The Receiver's diagnostics status says **Admission delay captured** when the first socket-read-to-`ProcessDatagram` interval exceeds 25 ms. This diagnostic threshold includes all packets entering that method, including packets subsequently rejected by admission.
4. After a suspect event, use **Export Diagnostics** and save the ZIP before closing the Receiver. The first flagged incident remains in memory while you finish driving. If admission never resumes or there is no “captured” message, a live export can still contain the worker's recent checkpoints. Share the ZIP and a brief note about what you observed. If several things happen in one session, the ZIP identifies the first flagged incident. Relaunch for a fresh capture.
5. To turn off this recorder, close the preview and launch normally with the environment variable unset, or return to 0.3.24. The normal diagnostics exporter still works. The admission files only appear in explicitly requested exports while this mode is enabled.

## Optional short Windows scheduling trace

Use this when you need OS-level attribution, or when the original stall is reproducible in a short drive. Use a separate **administrator PowerShell** window in the extracted preview folder. Start shortly before driving. The profile requests a circular memory trace (about 28 MiB of configured buffers before WPR adjustments), with context switches, ReadyThread, process/thread and module identity, hard faults, selected stacks, CLR GC and contention. The trace is system-wide and the oldest intervals may be overwritten. Stacks and ETW may add overhead, so compare ordinary in-app captures separately.

```powershell
wpr -start ".\DriveBenchAdmission.wprp!DriveBenchAdmission"
```

When the capture status appears or you observe a stall, safely end the driving session and use **Export Diagnostics** while WPR is still running. Stop WPR immediately after the export.

```powershell
wpr -stop "$env:USERPROFILE\Desktop\DriveBench-admission.etl"
```

Send the diagnostics ZIP and ETL from the same run. The analyzer can use the native thread IDs and exported clock marker directly. If WPR reports an existing recording, resolve it separately rather than canceling someone else's trace. If you started this trace and need to discard it, use `wpr -cancel`. If a PC lacks WPR, the in-app ZIP still works. This profile and native ETW behavior require Windows validation.

## What each checkpoint means

The ZIP contains `admission/manifest.json`, `admission/reader.jsonl`, and `admission/consumer.jsonl`. Times use DriveBench's existing monotonic microsecond clock. On Windows that clock comes from QPC. `order` is per worker. Join datagram stages by `ring_ordinal` (slot is `ordinal % 16`) and check `socket_read_us` and wire sequence, epoch and session. Wire fields are shape-checked and **unverified** until normal admission runs. They contain no token, key, address, control payload, or credential. A row with ordinal −1 is a worker-wide event or precedes slot assignment. `head - tail` gives occupancy as observed at the checkpoint, with independent snapshots subject to concurrent advancement.

| Checkpoint | Boundary |
|---|---|
| WORKER_START / EXIT | Worker lifecycle, with native Windows thread IDs and PID in the manifest |
| SOCKET_READ | Existing monotonic sample immediately after successful socket return. `flags` contains the byte count |
| READER_DROP | Invalid length (1), ring full (2), socket MessageSize exception (3) |
| PUBLISHED | Slot fields written and producer's head published |
| SET_ENTER / SET_RETURN | Checkpoints around `AutoResetEvent.Set`. Return uses `flags = 1` for true |
| RING_CHECK / WAIT_ENTER / WAIT_RETURN | Consumer about to test the ring, observed empty before the wait, then returned. Return uses `flags = 1` for true |
| CONSUME_ENTER / DEQUEUED | Consumer owns the slot, then finishes copying it and publishes the tail |
| PROCESS_CALL / PROCESS_ENTER / PROCESS_RETURN | Before the delegate call, the existing start timestamp inside `ProcessDatagram` before the gate, and after completion |

These checkpoints bracket user-mode operations. They do not mark the exact instant an OS thread becomes Ready or actually enters a kernel wait. Signals may coalesce while the consumer drains the ring. A single `Set` can allow consumption of several packets. A consumer can dequeue a published slot before the producer records `SET_RETURN`. Existing `INPUT_ADMISSION` records contain the later gate, decode and decision intervals.

Each lane stores the last 2,048 records. Once triggered, each continues up to 250 ms or 256 more records. There is no capture timer. The final flag on a lane may only be set when its next checkpoint arrives. A live export is not a simultaneous snapshot of both workers. Use `snapshot_end_order`, `overwritten_orders`, `unavailable`, `closed`, and `exited` to check coverage. `unavailable` counts attempted records in the retained range that could not be read consistently, including an in-progress write. Intentional truncation is different from missing worker activity. If the process exits before an explicit export, the admission history is lost.

### Interpreting the next long gap

| Pattern | What can be concluded |
|---|---|
| Published and signaled promptly, consumer Ready for most of the time | A matching ETW ReadyThread followed much later by switch-in localizes the gap to scheduling. Inspect CPU, priority and switches to establish why. An application timestamp alone cannot show Ready time. |
| Signal returned while the consumer apparently remained blocked | Inspect the same native TID's wait and switch-out stack, the readying thread and which wait operation actually owned the gap. Successful Set is not evidence that a particular wait consumed that signal. |
| Wait returned promptly, then dequeue was late | The delay was after the observed return. Check kernel scheduling, faults, CLR events and the next ring-check and consume markers. |
| Dequeue prompt, processing late | Separate `DEQUEUED → PROCESS_CALL` from `PROCESS_CALL → PROCESS_ENTER`. Use switches and stacks to separate off-CPU time from work executed. |
| CLR suspension overlaps the stall | Match runtime events to this process and the suspension interval, then check whether the affected thread stopped and resumed consistently with that interval. Clock overlap alone is insufficient. |
| Reader publication delayed | Compare socket return, publication and signal brackets. A publication gap precedes consumer wake analysis. It does not explain an earlier gap before Windows read the packet. |

### ETW clock join

In WPA or an ETW parser use provider `DriveBench-AdmissionDiagnostics` (GUID `7a88fa71-fdd8-4ed7-b451-47bc43a26877`), event 1 `ClockCorrelation`. Match its process ID and payload `qpc` to `pid` and `etw_marker_qpc_before`. If the marker is at trace-relative time `t` in seconds, with QPC frequency `F`, bracket the trace-relative time of an app checkpoint `u` in microseconds using `t + u/1e6 - etw_marker_qpc_after/F` through `t + u/1e6 - etw_marker_qpc_before/F`. Allow roughly one microsecond of conversion rounding and the trace timestamp resolution. Keep only the matching process and worker TIDs. Check ETW loss, rollover and the actual bracket width before interpreting a missing transition. A marker can exist even if the incident interval has already rolled out. If the marker is absent, retain the in-app timings and avoid aligning an ETL from another process using wall-clock guesses.

## Implementation and verification

- `ReceiveWorker.cs` and `RemoteReceiver.cs` add checkpoints around the existing queue and admission method. The normal-priority admission worker, AboveNormal reader and AboveNormal Output Host use the original wake-up and scheduling configuration.
- `AdmissionTrace.cs` holds two bounded preallocated `FlightRing` lanes. Storage for both lanes is approximately 416 KiB plus array and recorder overhead. Each lane has one writer. There is no per-datagram disk access, formatting or allocation, and no new locks, threads or timers. Native IDs are read once per worker. Clock reads and header parsing in the added paths are skipped when off. A parked worker that never reaches the trigger needs a live export or ETW.
- `FlightRecorder.cs`, `FlightJournal.cs` and the Receiver window add the opt-in entries to the normal atomic export. Serialization and clock-marker emission happen on the export task. Export can allocate memory and perform disk I/O, so do it after the driving segment.
- Tests use an isolated delayed callback to model the queued delay. It is not evidence of why the real Receiver stalled. PacketAge (40 ms), source hold (200 ms), Stop/Suspend/Resume, recovery rules, Output Host watchdog (150 ms), the ring protocol, authentication and network behavior retain their baseline implementation.

Reproduce on a .NET 10 SDK from the Windows source directory.

```powershell
dotnet build tests/DriveBench.NetworkTests -c Release -o network-bin
dotnet ./network-bin/DriveBench.NetworkTests.dll --admission-trace
dotnet ./network-bin/DriveBench.NetworkTests.dll --admission-trace-cost
dotnet ./network-bin/DriveBench.NetworkTests.dll
```

Run the same binary with `--pairing`, `--persistent-trust`, `--discovery`, `--idle-ipc`, `--worker-priority-check` and `--flight-check <directory>` for focused regressions. For Core run `dotnet run -c Release --project tests/DriveBench.Tests`. Automated Linux tests do not establish real Windows scheduling, GC stall attribution, mDNS on Wi-Fi, or ViGEm behavior. The diagnosis of the November 20 admission stall and earlier packet-delivery bursts remains open.
