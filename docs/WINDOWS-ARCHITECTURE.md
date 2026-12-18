# DriveBench Windows execution

Extract the complete archive and open `DriveBench.exe`. The application opens the user trust store, starts one neutral Host and scans the selected transport independently. A listener borrows the installation lease and shares its session gate. Confirmed edits check the reviewed revision and require a disconnected session. Stop retires the listener and Host while keeping local management available. Reopening resumes automatic preparation. Wi-Fi / LAN is the default until USB is selected. Windows trust and Android pairing stay in their existing stores.

## Production policy

| Area | Published Phase 5 B | Integrated Windows |
| --- | --- | --- |
| Movement IPC | Mode B selected both dedicated workers. Opening the root executable alone selected managed async IPC. | Windows always uses the dedicated writer and reader on overlapped named pipes. Each direction owns its completion event, buffer and cancellation drain. |
| Receiver feedback | Mode B selected dedicated feedback. Ordinary startup used async feedback. | Windows starts the dedicated worker with the existing capacity-one channel, cadence and native cancellable send. |
| Receiver compilation | The script supplied `DOTNET_TieredCompilation=0`. | The Receiver project writes `System.Runtime.TieredCompilation=false` into its own runtimeconfig. CoreCLR reads it before managed startup. |
| Host compilation | The script removed inherited tiering settings for the Host. The Phase 5 publish workflow supplied the loop optimization build flag. | Each Windows Host launch clears the Receiver tiering overrides. The Host runtimeconfig enables tiering and disables QuickJitForLoops. HostConnection clears inherited QuickJitForLoops overrides. `OutputLoop.Run` carries `AggressiveOptimization` in an ordinary build. |
| Movement spacing | The portable Phase 5 B and Windows 0.3.41 packages used managed waits. | On supported Windows, the Host uses a native high-resolution one-shot timer for fresh movement waiting on its spacing deadline. Ordinary movement spacing is 6 ms at 60/120 Hz or without a hint, 3.2 ms at 240 Hz and 1.6 ms at 500 Hz. Older clients retain their authenticated 165/200 Hz floors of 5/4 ms. Genuine button edges and mandatory neutralization retain priority. |
| Timing and diagnostics | The Mode B script also requested compact tracing. Minimal diagnostics was a build default. | Opening the executable or requesting compact tracing uses the same execution policy. Compact tracing is opt-in. |

The production packaging command is `./scripts/package-wifi.ps1 -ReceiverReadyToRunOnly`. Only the Receiver among DriveBench assemblies carries ReadyToRun code. The other components retain their own compilation policies.

The portable build uses .NET 10.0.14 and ships both component runtimeconfig files beside their executables. The root native launcher removes the two inherited tiering variables from its own process environment before launching Receiver. The direct Receiver executable uses its runtimeconfig in a clean environment. CoreCLR 10.0.14 checks a valid environment override before consulting runtimeconfig and gives `DOTNET_` priority over `COMPlus_`. Direct launch with an explicit override is therefore supported by the runtime. Startup metadata reports the runtimeconfig value and both observed environment inputs. Engineering EventPipe runs independently verify compilation behavior. The same `HostConnection` launch path applies the child environment policy to every newly created output process. [CoreCLR configuration](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/utilcode/configuration.cpp#L108) · [CoreCLR environment precedence](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/utilcode/clrconfig.cpp#L173)

The existing ingress and admission workers, watchdog, compact status mailbox, worker checkpoints, neutral barriers, freshness and epoch checks, Start/Menu transitions and XInput verification remain operational. The Receiver retires the previous Host before creating a replacement. The Phase 5 UDP shutdown joins both native workers before publishing completion. Performance defaults do not require a diagnostic recorder.

Normal Windows binaries ignore historical IPC, feedback and Host tiering selectors. `DriveBenchExecutionLab=true` enables comparisons for those settings in a development build. Movement wait selection has no environment or build switch. The managed-only comparison is an explicit regression fixture. Packaging uses the standard build. Non-Windows tests retain managed pipe support.

The Host creates a timer once on startup and arms it for movement spacing, source expiry or a button deadline. Input notification and cancellation can interrupt the wait. Probe-only waits use the existing managed path. An unsupported or failed timer creation leaves managed waiting active. The first arming error switches the rest of that Host's lifetime to managed waiting. The Host owns and releases its handle. Startup logs distinguish a created timer from an unavailable timer. The Host log and compact export report any subsequent arming fallback on normal retirement.

## Optional compact recording

1. In Help & diagnostics select **Start recording** and confirm the restart. Reconnect the phone when Receiver is ready. The restart changes the recording destination for this run.
2. Start Android latency recording if a matching phone trace is needed. Drive normally and note the time of any interruption.
3. Finish gameplay and select **Stop and save**. Receiver drains the session, retires the Host, saves the CSVs and returns to normal startup. Use **Open recordings folder** to find that run. Export the Android evidence separately when comparing a session.

The external `tools\Run-DriveBench-Application-Trace.cmd` remains available for a recorded startup with CSVs saved when you close Receiver normally. Both routes use the same Windows execution policy.

The recording includes bounded exceptions, histograms, worker and runtime identity, sequence correlation and coverage counts. Protected operational logs and controller checks continue during ordinary play. Forced termination can lose unflushed compact diagnostics.

The Host compact export includes `host_movement_wait` and a `HostMovementWait` lane. Categories count actual wait returns by cause. Codes 0, 1 and 3 are managed cancellation, input and timeout. Codes 4, 5, 6 and 7 are cancellation, input, timer signal and timeout while the native timer was armed. The overshoot metrics measure the time from the absolute deadline to a timed wait's observed return, with early observations counted as zero. Input and cancellation are excluded from overshoot. `HostCompleted` metric 4 measures eligibility to selection for a matching fresh movement sequence. Through Host 0.3.36 at 7362bc6 it omitted every button transition. The digital pacing correction includes combined transitions selected at or after the ordinary movement deadline. Earlier combined reports still count as fresh updates in metric 1 but have no ordinary eligibility interval. A button edge repeating applied movement leaves the movement deadline intact. Probes and neutral barriers retain their existing timing. Rare wait overruns of at least 5 ms retain up to 128 individual rows.

## Rollback

Close Receiver and open `DriveBench.exe` from your previous verified extraction. Keep each package intact. Saved pairing lives outside the installation directory.

## Historical experiments

### Phase 7A compact timing

The only scheduling setting changed by Phase 7A is the Host movement floor, from 8 ms to 6 ms. Use Host version and source revision to identify recordings. The native timer continues to target the monotonic movement deadline and fall back to managed waiting. Neutral barriers, button transitions and source expiry retain their existing treatment.

Compact recording already exports `HostMovementWait` counts and wake categories, including native and managed wakes. `HostCompleted` retains the count of newly applied armed sequences, fresh completion gaps, and readback categories. Use the armed completion window and the fresh count when interpreting the recorded rate. Wait events may include input interruptions and multiple waits for one movement, so they are not a count of inputs delayed. Metric definitions and recording formats are unchanged. Phase 7A performance awaits physical validation.

## Starting the Receiver (Phase 8A)

The root launcher starts the bundled Receiver. The Receiver acquires its per-user
instance lock, reads preferences, applies appearance and text scaling, and builds
the caption, navigation and Connection view before showing the window. Pairing,
Saved phones, Diagnostics and Settings are constructed once on first use. Their
operational state is owned by the same Receiver components and updated
independently of page construction. The explicit build-details action reads Host
metadata off the WPF dispatcher.

Loading the window starts adapter enumeration and remembered-address validation
off the dispatcher. A valid saved selection lets connection preparation proceed.
Portable package probes and trust-store opening run together off the dispatcher.
The authenticated listener is bound before starting the Host. Existing IPC, Host
startup, and neutral output readiness rules still apply. An unchanged, validated
preference file is kept as-is. Changes still write atomically. USB scopes and
LAN identity are revalidated as before.

Trust initialization validates the saved private key before the TLS server
imports the certificate for its own lifetime. Phase 8A retains both imports.
Sharing the import would require a proven ownership design for Schannel, renewal,
failed startup, and disposal. One-time runtime/WPF initialization, required
preferences/theme loading, and optional recording startup checks remain ahead
of first render. Host readiness waits and listener/Host ownership order were
kept to avoid changing activation or recovery semantics. The runtime, compilation
policy and package structure are unchanged.

### Startup timing in Windows diagnostics

Open **Diagnostics → Export Windows diagnostics**. In the Windows summary,
`Startup timing v1` lists one elapsed time in milliseconds per attained
milestone. Timings use Windows QueryPerformanceCounter (QPC) through the
launcher and .NET Stopwatch. The report uses launcher entry as the origin when
the launcher supplied a valid QPC stamp. Direct starts and recording restarts
use the earliest managed Receiver code as the origin.

- `FirstContentRendered` is WPF's notification. It does not measure when pixels
  became visible on the monitor. `DispatcherInput` is the first queued
  input-priority checkpoint following that notification.
- Enumeration milestones describe the first scan. Validation and preparation
  milestones refer to the first automatic attempt. If launch has no saved
  connection or an adapter is unavailable, later milestones can be absent.
- `ListenerReady` marks completion of listener startup. `ControllerReported`
  marks successful IPC attachment and Host readiness. `ControllerNeutralReady`
  marks the existing neutral-readiness check. Neither implies a phone is
  authenticated or the game is consuming controls.
- Missing milestones are reported as unavailable or not reached. A failed
  automatic preparation can record the stage, exception class and numeric error
  without recording credentials, keys or exception messages. The report does
  not track later manual sessions or Host replacement.

For a physical check, extract the entire ZIP to a new folder, close other
Receivers, open its root DriveBench.exe with the usual adapter connected, and
export diagnostics after the remembered listener and controller are ready.
Check that the window responds immediately to navigation, the phone reconnects,
and controls arm normally. Keep the Phase 7B.4 installation separately
extracted for rollback. Changes to startup timing and gameplay performance have
not been measured in this candidate.

## Phase 8C startup candidates

The reference is the published Phase 8B Windows package at
`c727f6990268b582ea32c82df1389734d740f457`. The pending flat-phone button
follow-up and Android are outside this branch.

### What the startup path does

| Interval | Work on the path | Phase 8C decision |
| --- | --- | --- |
| Launcher through managed entry | Resolve the portable executable, create its process, load the bundled runtime and enter managed code. | Keep the launcher and deployment. Its QPC stamp distinguishes an ordinary launch from direct execution or recording restart. |
| Managed entry through OnStartup | Construct the WPF application, initialize its dispatcher and previously load the application dictionary via generated initialization. | Load the same dictionary after the instance lock. A duplicate avoids that work. Ordinary launches still need the dictionary. |
| Recording setup through preferences/theme | The original interval also included diagnostic metadata formatting, the Window base constructor and field initializers, special-folder resolution, and JSON. | Desktop lookup runs only if a detailed report is written. Normal startup skips debug-message formatting with no debugger. Read the bounded preference file through a single handle and use generated JSON metadata. |
| Theme through first render | Apply registry-backed theme/text scale and accessibility colors, parse the initial BAML, connect events, set up native chrome, and measure/layout/paint. Shared WPF styles and template bodies are already deferred by WPF where supported. | Keep the font, resources and visual tree. Size changes now run width-only composition only when width changes. The connected preview is collapsed, but its tree is constructed early. Keep it there to avoid a construction spike when the phone becomes active. |
| Adapter validation through listener | Enumerate adapters and open trust in background operations, bind the authenticated listener, configure LAN discovery if applicable, and save effective settings. | Keep ownership and ordering. The second certificate import stays separate for Schannel and renewal lifetime. The LAN identity recheck remains fresh. |
| Listener through Host neutral | The Receiver creates IPC resources and starts Host. Host connects its pipe, initializes ViGEm and the virtual pad, runs XInput slot/neutral verification and enumeration-cache alignment, then publishes completed status. Receiver sees pipe status or observes the completed mailbox through the existing watchdog. | Replace the Receiver's 10 ms and 20 ms startup polling loops with waits notified by authoritative status, fault or closure. Preserve 10 s and 2 s budgets, current-epoch neutral, cancellation, and process retirement. Keep Host and its internal verification wait unchanged. |

The physical Phase 8A report was a recording restart. Its 340 ms boundary
covered more than preferences. Its 705 ms shell interval included BAML and
construction. Its 507 ms IPC-to-controller interval included multiple Host and
Receiver stages. The single measured certificate import was about 19 ms.
These observations support separating the stages without assigning a time
saving to an individual change.

The native status mailbox carries completed Host observations and does not
signal independently. Phase 8C still uses the existing 25 ms supervisor
observation cadence for that mailbox. The new continuation notification occurs
when a qualifying observation is available. It does not change the Host,
runtime configuration, IPC writer, watchdog, feedback or input policies.

### Variant and timing evidence

Candidate A uses the existing publishing policy. Candidate B compiles only
`DriveBench.Receiver.dll` using non-composite Crossgen2. The published
experimental DLL replaces its IL counterpart inside a copy of the conventional
payload. The verifier checks the PE ReadyToRun header and requires all other
payload files to match by SHA-256, apart from the regenerated checksum
inventory. It also compares the original runtime configurations and bundled
ReadyToRun framework assemblies against the published Phase 8B ZIP.
The Receiver-only compilation policy was subsequently adopted for production.

`Startup timing v2` preserves the original milestone boundaries and adds
OnStartup entry, application dictionary load, window creation/constructor,
preference access/read, BAML entry, Show entry, and Host preparation and
neutral-wait entry. The export includes the exact source, observed bundled
image format and runtime configuration. The variant is determined by reading
the deployed Receiver PE header only when exporting. These intervals cannot
time JIT, driver initialization or monitor presentation in isolation.

To compare physically, close all Receivers and use the same Windows user,
display settings and remembered USB connection. Start the root
`DriveBench.exe` in each separate extraction. Export Windows diagnostics
after controller readiness without restarting for recording. Compare launcher
to ContentRendered, DispatcherInput, ListenerReady and ControllerNeutralReady.
Record cold and warm runs separately and keep the launch conditions comparable.
Confirm reconnect, steering and nonzero posture reacquisition in the usual
120 Hz USB gameplay session. A single launch does not establish a reliable
difference. Automated startup measurements and profiling were omitted.
