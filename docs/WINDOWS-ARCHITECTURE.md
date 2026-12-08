# DriveBench Windows execution

Extract the complete archive and open `DriveBench.exe`. Choose USB or local network on first use. On subsequent launches Receiver prepares the saved connection after validating the same adapter and transport. Android 0.3.61-phase6 and 0.3.60-minimal use the same protocol. Windows trust and Android pairing stay in their existing stores.

## Production policy

| Area | Published Phase 5 B | Integrated Windows |
| --- | --- | --- |
| Movement IPC | Mode B selected both dedicated workers. Opening the root executable alone selected managed async IPC. | Windows always uses the dedicated writer and reader on overlapped named pipes. Each direction owns its completion event, buffer and cancellation drain. |
| Receiver feedback | Mode B selected dedicated feedback. Ordinary startup used async feedback. | Windows starts the dedicated worker with the existing capacity-one channel, cadence and native cancellable send. |
| Receiver compilation | The script supplied `DOTNET_TieredCompilation=0`. | The Receiver project writes `System.Runtime.TieredCompilation=false` into its own runtimeconfig. CoreCLR reads it before managed startup. |
| Host compilation | The script removed inherited tiering settings for the Host. The Phase 5 publish workflow supplied the loop optimization build flag. | Each Windows Host launch clears the Receiver tiering overrides. The Host runtimeconfig uses the .NET default. `OutputLoop.Run` carries `AggressiveOptimization` in an ordinary build. |
| Movement spacing | The portable Phase 5 B and Windows 0.3.41 packages used managed waits. | On supported Windows, the Host uses a native high-resolution one-shot timer for fresh movement waiting on its spacing deadline. The published 0.3.33 baseline uses 8 ms. The isolated Phase 7A Host 0.3.34 uses 6 ms. |
| Timing and diagnostics | The Mode B script also requested compact tracing. Minimal diagnostics was a build default. | Opening the executable or requesting compact tracing uses the same execution policy. Compact tracing is opt-in. |

The portable build uses .NET 10.0.14 and ships both component runtimeconfig files beside their executables. The root native launcher removes the two inherited tiering variables from its own process environment before launching Receiver. The direct Receiver executable uses its runtimeconfig in a clean environment. CoreCLR 10.0.14 checks a valid environment override before consulting runtimeconfig and gives `DOTNET_` priority over `COMPlus_`. Direct launch with an explicit override is therefore supported by the runtime. Startup metadata reports the runtimeconfig value and both observed environment inputs. Engineering EventPipe runs independently verify compilation behavior. The same `HostConnection` launch path applies the child environment policy to every newly created output process. [CoreCLR configuration](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/utilcode/configuration.cpp#L108) · [CoreCLR environment precedence](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/utilcode/clrconfig.cpp#L173)

The existing ingress and admission workers, watchdog, compact status mailbox, worker checkpoints, neutral barriers, freshness and epoch checks, Start/Menu transitions and XInput verification remain operational. The Receiver retires the previous Host before creating a replacement. The Phase 5 UDP shutdown joins both native workers before publishing completion. Performance defaults do not require a diagnostic recorder.

Normal Windows binaries ignore historical IPC, feedback and Host tiering selectors. `DriveBenchExecutionLab=true` enables comparisons for those settings in a development build. Movement wait selection has no environment or build switch. The managed-only comparison is an explicit regression fixture. Packaging uses the standard build. Non-Windows tests retain managed pipe support.

The Host creates a timer once on startup and arms it only when fresh movement is waiting for the movement deadline. Input notification and cancellation can interrupt the wait. Source expiry, Start/Menu and probe waits use the existing managed path. An unsupported or failed timer creation leaves managed waiting active. The first arming error switches the rest of that Host's lifetime to managed waiting. The Host owns and releases its handle. Startup logs distinguish a created timer from an unavailable timer. The Host log and compact export report any subsequent arming fallback on normal retirement.

## Optional compact recording

1. In Help & diagnostics select **Start recording** and confirm the restart. Reconnect the phone when Receiver is ready. The restart changes the recording destination for this run.
2. Start Android latency recording if a matching phone trace is needed. Drive normally and note the time of any interruption.
3. Finish gameplay and select **Stop and save**. Receiver drains the session, retires the Host, saves the CSVs and returns to normal startup. Use **Open recordings folder** to find that run. Export the Android evidence separately when comparing a session.

The external `tools\Run-DriveBench-Application-Trace.cmd` remains available for a recorded startup with CSVs saved when you close Receiver normally. Both routes use the same Windows execution policy.

The recording includes bounded exceptions, histograms, worker and runtime identity, sequence correlation and coverage counts. Protected operational logs and controller checks continue during ordinary play. Forced termination can lose unflushed compact diagnostics.

The Host compact export includes `host_movement_wait` and a `HostMovementWait` lane. Categories count actual wait returns by cause. Codes 0, 1 and 3 are managed cancellation, input and timeout. Codes 4, 5, 6 and 7 are cancellation, input, timer signal and timeout while the native timer was armed. The overshoot metrics measure the time from the absolute deadline to a timed wait's observed return, with early observations counted as zero. Input and cancellation are excluded from overshoot. `HostCompleted` metric 4 measures eligibility to selection for a matching fresh movement sequence. Rare wait overruns of at least 5 ms retain up to 128 individual rows.

## Rollback

Close Receiver and open `DriveBench.exe` from your separate Receiver 0.3.42 / Host 0.3.33 extraction. Keep the existing Android APK and saved pairing. [Windows 0.3.42 rollback](https://github.com/zariouh/drivebench/releases/tag/windows-precise-wait-v0.3.42)

### Phase 7A compact timing

The only scheduling setting changed by Phase 7A is the Host movement floor, from 8 ms to 6 ms. Use Host version and source revision to identify recordings. The native timer continues to target the monotonic movement deadline and fall back to managed waiting. Neutral barriers, button transitions and source expiry retain their existing treatment.

Compact recording already exports `HostMovementWait` counts and wake categories, including native and managed wakes. `HostCompleted` retains the count of newly applied armed sequences, fresh completion gaps, and readback categories. Use the armed completion window and the fresh count when interpreting the recorded rate. Wait events may include input interruptions and multiple waits for one movement, so they are not a count of inputs delayed. Metric definitions and recording formats are unchanged. Phase 7A performance awaits physical validation.
