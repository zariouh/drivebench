# Host hardening phase 3

Receiver 0.3.38 and Host 0.3.30 follow Phase 2 commit `60bce3b195f393c8ee9ee3681aae4353c14cea2a`. Keep the existing Android 0.3.60-minimal APK and Windows pairing profile. Preserve separate extraction folders for Phase 2 and Phase 3.

The Phase 3 release compiles the single long-running `OutputLoop.Run` method with `AggressiveOptimization`. This moves the method's optimization to its first compilation and forgoes dynamic PGO in that method. Tiering and PGO settings elsewhere, the IPC profile choices and the functional watchdog remain available. Engineering trials build the same source with and without the attribute. The comparison uses B in both releases.

The exact Phase 2 Host compiled an OSR body for `OutputLoop.Run` on the output thread. At 90 Hz it began 54.792 seconds into the Windows run. A 60 Hz run with 25 seconds of prior active work reached the same transition at 57.068 seconds after measurement began. This placement supports a work-count trigger. The supplied physical recordings contain no runtime events, so they cannot establish how much of their longer gaps came from compilation.

## Physical comparison

Run **tools/Run-DriveBench-Application-Trace.cmd** and choose **B**. Use the same USB cable, game, settings, Windows workload and similar armed recording windows. Include at least three minutes of active control, with enough time to capture events after the second minute. The launcher records the runtime profile and IPC mode in the Desktop folder name. Mode A remains available for asynchronous IPC comparison. Close Receiver after the session to flush its compact files. End gameplay before exporting on Android.

Send the Android latency CSV and the two Windows CSVs from the matching labeled folder. Note any interruption you felt and whether you were driving or exporting. To roll back, close Phase 3 and launch the separate Phase 2 extraction in B mode. Saved pairing remains available.

## Post-wake boundaries

The `HostGapPostWake` lane retains 128 entries for Host completion gaps of at least 50 ms or for an observed wait-return-to-next-iteration interval of at least 5 ms. Join the row to the other gap lanes by instance, epoch, sequence and selection timestamp A when those lanes are available. Historical compact fields retain their definitions.

| A | B | C | D | E | F | G | Flags |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Final selection | Recorded wait return | Wait-return checkpoint entry | Checkpoint return | Continuation immediately before the loop back edge | First iteration entry after that wait | Final iteration number | Iterations from the wait's iteration to final selection |

A zero timestamp means unavailable or inapplicable. Relative times use the Windows monotonic clock. These samples can distinguish a delay around the checkpoint from a delay on the path into the next iteration. Preemption can occur between any two samples. The evidence does not by itself identify the runtime, OS or hardware mechanism. Records retain the last relevant wait, so flags above one identify intervening iterations. Compact coverage reports omitted and overwritten records. A forcibly terminated Host can lose recent in-memory records.

`host_worker_start` is sampled at the beginning of the output loop. `host_runtime` records the running .NET version, compiled loop profile and relevant inherited runtime overrides. An override labeled default is an absence of an override. Effective tier behavior in engineering trials comes from CLR events.

## Engineering trials

The Windows runtime workflow matches the published Phase 2 ZIP by its known SHA-256. It runs production Host processes over Mode B named pipes for 185 seconds per trial using a dry-run backend and compact diagnostics. It isolates the targeted loop attribute, process-local tiering and PGO settings, and varies the pre-activation idle time, prior active work and synthetic rate. A separate EventPipe engineering collector joins CLR JIT and suspension timestamps to the Host QPC clock. It is excluded from this portable ZIP and unnecessary for physical validation.
