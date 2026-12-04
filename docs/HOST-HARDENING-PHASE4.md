# Host hardening Phase 4

Receiver 0.3.39 and Host 0.3.31 derive from Phase 3 commit `d0d4852067b36847a457962f51cba261ca4d8829`. The existing Android 0.3.60-minimal APK and saved pairing work with this Windows release. Phase 3's single-method output-loop optimization remains in every profile.

## Physical comparison

Extract the ZIP to a separate directory. Open **tools\Run-DriveBench-Application-Trace.cmd**. Choose **B** for the physical-test candidate with dedicated UDP feedback and Receiver tiering disabled. **A** is the comparison with asynchronous feedback and default tiering in both processes. Both choices use dedicated reader and writer IPC, the usual Host tiering settings, and the Phase 3 optimization. The launcher shows the selected settings and includes them and the source revision in the Desktop folder name. The ordinary DriveBench executable remains available.

For a physical comparison, use the same USB connection, game, and settings as usual. Drive for at least three active minutes. Finish gameplay before exporting Android timing, close the Windows Receiver to save the compact timing files, and keep the matching Windows folder and Android export. Note the approximate timing of interruptions you felt. To roll back, close Phase 4 and run your separate Phase 3 extraction in Mode B. Keep the existing pairing and Android APK.

## Engineering profiles and evidence

The launcher accepts optional `T0`, `TH`, `TR` and `TB` command-line arguments for engineering comparisons. Each starts both processes with the profile selected before .NET initialization. `T0` uses defaults, `TH` disables tiering in Host, `TR` disables tiering in Receiver and `TB` disables it in both. An explicitly default Host removes both inherited tiering overrides before it starts. The effective runtime behavior in CI is checked using CLR method compilation events.

Dedicated feedback uses one reader for the existing capacity-one feedback channel, one native waitable send from the existing bound socket, and no managed continuation for scheduling or I/O completion. The normal send retains its existing 50 ms cadence. Paused neutral echoes retain the separate admission cadence. Disconnect and shutdown cancel the pending send and drain it before its buffer and native storage are released. The final active-session and epoch check remains under the session gate. Socket I/O starts outside that gate.

Compact CSVs include `execution_profile` and one-time thread IDs for the dedicated workers. `FeedbackProcessing` reports generation to dequeue, lateness beyond the later of generation and the first eligible send deadline, and the amount of pacing remaining at generation. The pre-existing `FeedbackCoalesced` lane counts replacement by the sender. `FeedbackOverwrite` counts replacements in the capacity-one channel. Counts describe unsent feedback that another status superseded. `HostRead` metric 1 measures from frame read through the return of mailbox admission. Compact histograms cover each recording in full and exceptional rows remain bounded.

CI exercises the actual Receiver transport, authenticated TLS/UDP test peer, native named pipes and the separate production Host process with its dry-run backend. The test peer shares the Receiver workload process, so process resource totals include the peer and WPF rendering is absent. Only engineering trials collect EventPipe data. Gameplay recordings continue to use the compact application recorder.
