# DriveBench Windows execution

Extract the complete archive and open `DriveBench.exe`. Select your existing USB or Wi-Fi connection in Receiver and connect or reconnect on your phone. Android 0.3.61-phase6 and 0.3.60-minimal use the same protocol. Windows trust and Android pairing stay in their existing stores.

## Production policy

| Area | Published Phase 5 B | Integrated Windows |
| --- | --- | --- |
| Movement IPC | Mode B selected both dedicated workers. Opening the root executable alone selected managed async IPC. | Windows always uses the dedicated writer and reader on overlapped named pipes. Each direction owns its completion event, buffer and cancellation drain. |
| Receiver feedback | Mode B selected dedicated feedback. Ordinary startup used async feedback. | Windows starts the dedicated worker with the existing capacity-one channel, cadence and native cancellable send. |
| Receiver compilation | The script supplied `DOTNET_TieredCompilation=0`. | The Receiver project writes `System.Runtime.TieredCompilation=false` into its own runtimeconfig. CoreCLR reads it before managed startup. |
| Host compilation | The script removed inherited tiering settings for the Host. The Phase 5 publish workflow supplied the loop optimization build flag. | Each Windows Host launch clears the Receiver tiering overrides. The Host runtimeconfig uses the .NET default. `OutputLoop.Run` carries `AggressiveOptimization` in an ordinary build. |
| Timing and diagnostics | The Mode B script also requested compact tracing. Minimal diagnostics was a build default. | Opening the executable or requesting compact tracing uses the same execution policy. Compact tracing is opt-in. |

The portable build uses .NET 10.0.14 and ships both component runtimeconfig files beside their executables. The root native launcher removes the two inherited tiering variables from its own process environment before launching Receiver. The direct Receiver executable uses its runtimeconfig in a clean environment. CoreCLR 10.0.14 checks a valid environment override before consulting runtimeconfig and gives `DOTNET_` priority over `COMPlus_`. Direct launch with an explicit override is therefore supported by the runtime. Startup metadata reports the runtimeconfig value and both observed environment inputs. Engineering EventPipe runs independently verify compilation behavior. The same `HostConnection` launch path applies the child environment policy to every newly created output process. [CoreCLR configuration](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/utilcode/configuration.cpp#L108) · [CoreCLR environment precedence](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/utilcode/clrconfig.cpp#L173)

The existing ingress and admission workers, watchdog, compact status mailbox, worker checkpoints, neutral barriers, freshness and epoch checks, Start/Menu transitions and XInput verification remain operational. The Receiver retires the previous Host before creating a replacement. The Phase 5 UDP shutdown joins both native workers before publishing completion. Performance defaults do not require a diagnostic recorder.

Normal Windows binaries ignore old IPC, feedback, Host tiering selector and precise-wait variables. `DriveBenchExecutionLab=true` enables comparison settings in a development build. Packaging explicitly uses the standard build. Non-Windows tests retain managed pipe support. Historical evaluation tools and published packages remain available for engineering comparisons.

## Optional compact recording

1. Close Receiver and open `tools\Run-DriveBench-Application-Trace.cmd` once. This requests compact Windows timing in a new desktop folder and starts the same `DriveBench.exe`.
2. Start Android latency recording if a matching phone trace is needed. Drive normally and note the time of any interruption.
3. Finish gameplay before exporting. Close Receiver normally to flush the Receiver and Host CSVs. Keep those CSVs with the Android export when comparing a session.

The recording includes bounded exceptions, histograms, worker and runtime identity, sequence correlation and coverage counts. Protected operational logs and controller checks continue during ordinary play. Forced termination can lose unflushed compact diagnostics.

## Rollback

Close the integrated Receiver and launch the separate extraction of the original Phase 5 release using its Mode B launcher. Keep the existing Android APK and saved pairing. [Phase 5 rollback](https://github.com/zariouh/drivebench/releases/tag/stability-phase5-v0.3.40-minimal)
