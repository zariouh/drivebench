# DriveBench completed-output status correction

Candidate Windows Receiver 0.3.13 / Host 0.3.14, with Android Preview 0.3.31 at 60 Hz. Managed Wait stays the default. The change addresses the startup watchdog failures recorded in the Receiver 0.3.12 test.

## Confirmed observation failure

The receiver supervised the most recent completed-output timestamp received over its named pipe. The host output loop and pipe status publisher execute independently. A separate asynchronous task waits on a 40 ms timer, snapshots OutputLoop.Status, encodes it, and awaits a pipe write. A receiver task awaits and decodes the reverse pipe stream. Only completion of that path updates HostConnection._progress. OutputLoop can keep submitting, reading back, and probing the device while either status task is delayed.

The latest physical log establishes that this happened at startup.

| Age at watchdog trip | First host, PID 2324 | Second host, PID 3232 |
| --- | ---: | ---: |
| Completion observed through pipe | 169.4 ms | 159.7 ms |
| Successful backend submission return | 17.4 ms | 10.4 ms |
| Backend readback completion | 17.2 ms | 10.4 ms |
| Input frame read | 11.8 ms | 162.0 ms |
| Last pipe write started | 169.3 ms | 157.3 ms |
| Last pipe write completed | 169.0 ms | missing |

Both had zero phone sessions and zero UDP packets. The third host ran from 22:21:17 UTC until normal closure at 22:48:20 UTC, including the subsequent reconnect tests. That successful interval leaves the earlier two failures intact as evidence.

The first failure shows that no new status write began while output continued. The second shows an outstanding WriteAsync without a recorded continuation past it. The existing markers cannot distinguish a pending kernel write from a delayed .NET I/O continuation, or distinguish a delayed timer from an unscheduled status task. The small host lock is shared with input admission and status snapshots, and neither Submit, readback, nor pipe I/O runs under that lock. Recent frame reads and readback therefore argue against a lock held continuously across the whole failure. Windows scheduler or I/O tracing would be needed to name the underlying stalled OS operation. The confirmed software defect is the watchdog equating delayed status transport with stalled output despite recent backend completions.

[Physical receiver log](https://chatgpt.com/library?file_id=libfile_d3b747992cb48191b0e8fc73ef430931&account_id=personal) · [Physical host log](https://chatgpt.com/library?file_id=libfile_5fa6bf3de8ac8191b1545e89873181cb&account_id=personal)

## Correction and safety

For matched Windows peers, the output writer commits the actual HostStatus to an instance-scoped shared-memory mailbox immediately after Submit and readback return. That record carries CompletedTicks, AppliedSequence, Epoch, the actual report, lease state, and backend/readback flags. The receiver polls this record from its existing 25 ms supervisor and feeds it through the existing ObserveStatus path before applying the same 150 ms stale-progress test. New Windows hosts use the shared completed-report transport for status. The asynchronous reverse pipe publisher remains the compatibility fallback when a shared mailbox is unavailable. Input frames continue through the original named pipe.

The mailbox keeps one fixed 40-byte HostStatus payload plus a revision. A single writer marks an in-progress copy with an odd revision and commits with an even revision, with memory barriers around the copy. Readers try at most three copies and accept only a stable revision. Each view owns one reusable byte buffer. A zero, incomplete, invalid, or future-dated completion is rejected. Each new host owns a newly created, uniquely named mapping. Existing pipe status remains readable for compatibility with older hosts.

The watchdog still kills a host when actual completed reports stop advancing for 150 ms. Its timestamp is produced after the backend and readback, and repeated reads preserve that original timestamp. Input arrival, status-reader activity, and a generic heartbeat cannot renew it. The optional diagnostic markers remain independent and append a completed-report-publication marker.

Input safety still uses the original absolute deadlines, authenticated epochs, Stop/Suspend and explicit Resume. If forward input IPC blocks, the host's existing lease expires and submits neutral. Its completed record then reports Expired. The receiver issues a new neutral epoch, and CanArm remains false until that exact neutral state is actually submitted and acknowledged. Completed idle probes show that the output writer is alive while the source lease determines input authority.

Named shared memory is a Windows facility already used by DriveBench's optional progress diagnostics. The implementation uses a separate mapping for coherent completed reports. The .NET IPC primitives are documented by Microsoft. [Memory-mapped files](https://learn.microsoft.com/en-us/dotnet/standard/io/memory-mapped-files)

## Exact source changes

- Core/HostStatusMailbox.cs adds the bounded single-writer completed-report mailbox. Core/AssemblyInfo.cs exposes the test constructor to the existing network test assembly.
- Core/Protocol.cs adds a reusable-buffer overload of HostStatus.Encode. The 40-byte status payload and existing Encode API are preserved. InputFrame, LAN input/status formats, admission checks, source timing and lease calculation are untouched.
- Host/OutputLoop.cs commits the completed HostStatus outside its input gate after backend work. Host/Program.cs opens the mailbox and chooses direct completed status or the legacy pipe publisher at startup. Its log reports shared-status=True when active.
- Transport/HostConnection.cs creates the mailbox before launching the child, consumes committed status before watchdog evaluation, preserves the normal epoch/status processing, and retains the view until supervision has exited. The complete fault record is assembled and published before the failure flag, so startup code cannot read a partially assembled diagnostic. Watchdog logs identify completion-source=shared-report or pipe and retain the old pipe ages for diagnostics.
- Core/HostProgressTrace.cs appends the completed-report-published timestamp. Receiver/Host project versions and the advertised receiver version identify the matched build.
- Network test files add the fault injection and mailbox checks described below. Android adds one JVM regression test for neutral confirmation expiry. Android production code and presentation are byte-identical to Preview 0.3.31.

## Resume presentation

SessionCoordinator.refreshNeutral requires a neutral proof for the current epoch whose original send time is at most 100 ms old. Sender planning, feedback and ACK processing refresh that condition. A gap between signed neutral feedback can temporarily set neutralConfirmed=false while the session stays PAUSED. ConnectionPolicy then disables Resume, and CockpitHud shows Waiting for neutral. Fresh valid neutral feedback restores Resume without arming, changing the epoch, clearing controls, or recording a new pause.

The added regression reproduces that expiry and restoration and asserts that an attempted Resume during the gap is rejected. The message and disabled action follow the same state. A 100 ms UI refresh can make the transition visible for one frame. The physical recording lacks per-frame neutral-proof times, so it cannot attribute every reported flicker, but this source path explains the described transition without inconsistent controller intent. The candidate retains that safety indication and its existing presentation.

## Physical validation

Extract the whole Windows package into a new folder and retain Android Preview 0.3.31 at 60 Hz. From PowerShell in that folder, launch with progress diagnostics enabled.

```powershell
Remove-Item Env:DRIVEBENCH_PRECISE_OUTPUT_WAIT -ErrorAction SilentlyContinue
$env:DRIVEBENCH_WATCHDOG_TRACE = '1'
Start-Process .\DriveBench.Receiver.exe
Remove-Item Env:DRIVEBENCH_WATCHDOG_TRACE
```

Click Start receiver and leave the controller phone disconnected for two minutes. Repeat several cold receiver launches. Check the newest host.log startup for shared-status=True and the receiver's Output ready event for completion-source=shared-report. Then repeat ten Home, reopen, Reconnect and manual Resume attempts. Keep the receiver open between those ten attempts. Repeat the same test with DRIVEBENCH_PRECISE_OUTPUT_WAIT=1 for the separate Precise Wait run.

If a host restarts, save the Desktop DriveBench-receiver-timing.log, %LOCALAPPDATA%\\DriveBench\\host.log, and the Android Connection report before restarting the receiver. Include the clock time, mode, and whether a phone had connected. The new watchdog entry can compare its coherent completed-report age against submit, readback, and completed-report-publication markers. Native Windows/ViGEm validation remains necessary even when the portable fault-injection tests pass.

## Automated verification

The portable tests use the production HostConnection, OutputLoop and InputLease over TCP loopback, with a nonpersistent anonymous mapping and simulated backend. Faults pause the status task, hold reverse writes pending, block forward writes, and separately stall Submit or readback. The pipe-only control reproduced the old watchdog trip while backend work remained recent. The direct completed-report case survived the same withheld status. Each requested wait mode completed ten real TLS/UDP reconnects with blocked reverse status, explicit Resume, fresh throttle, Stop and neutral acknowledgment. Linux exercises the managed fallback for the Windows-only precise timer. A native Windows child-process mapping check is included in --status-delivery and runs when the test is executed on Windows.

The mailbox stress test published 50,000 reports while a reader checked correlated timestamp, sequence, epoch and axis fields. It rejected an incomplete revision and verified the pre-existing 40-byte HostStatus golden encoding. One thousand warmed publish/read pairs allocated zero bytes on the measured Linux thread.

The existing 120-cycle reconnect suite and 300 watchdog/epoch-ordering cases passed. The 21 Core checks, production output-loop tests, rate/expiry/recovery loopback, capture loopback and five analyzer tests passed. The canonical network suite still stops at the previously reproduced Linux 120–150 ms hold assertion after 114 checks. A test-only continuation made that assertion nonfatal and passed 148 checks overall. The canonical assertion is retained.

A short 60 Hz in-memory comparison submitted all 180 frames in each of four runs. Host acceptance → backend callback median/P95/P99/max in ms was 0.016/0.070/0.925/0.933 and 0.010/0.046/0.486/0.666 for the old output loop, and 0.012/0.048/0.302/0.552 and 0.015/0.054/0.514/1.030 with the new completed-report publication. The combined Linux harness used 7.31–11.95% of one logical core on the baseline and 8.66–9.04% on the candidate. These short scheduler measurements exclude Windows IPC and ViGEm, and provide no physical-device latency or CPU improvement claim.

Both self-contained Windows x64 publishes passed with locked dependencies. Native named-pipe process integration could not run in this Linux sandbox because AF_UNIX socket creation returns EPERM. The portable output loop, coherent-copy logic, blocked transport and lifecycle tests ran. Windows mapping, wait mode, driver behavior and field startup still need the device procedure above. During normal shared-status operation, missing pipe-status timestamps are expected because the legacy reverse writer is inactive.

The unchanged Android production app compiled successfully and all 234 JVM tests passed, including the new neutral-confirmation regression. The device APK stays Preview 0.3.31.
