# Host 0.3.28 minimal-diagnostics candidate

This Windows-only candidate uses the Android 0.3.60-minimal APK from the original compact experiment. The comparison baseline is Receiver 0.3.35 / Host 0.3.27 from commit `0d229f47452db7ad9de986060f62de3e39f9c75d`. Both bundles use the same phone protocol, 40-byte pipe format and local completion mailbox. Launch the candidate's own `DriveBench.exe` from a new extraction directory. Close it and launch the original minimal bundle to roll back. The Windows user profile continues to own pairing identity and trusted phones.

The single output worker selects a neutral barrier, button transition, fresh movement, probe, wait or termination. It converts the next monotonic deadline to a relative wait after its checkpoint. Before a backend call it commits the selection under the state gate, verifying revocation, cancellation, source expiry and any applicable button deadline. The gate is released before native submission. A later revocation can still race that handoff or an already executing native operation. Normally a newer analog state is applied in the following iteration, with the existing movement spacing and source expiry. A neutral barrier takes precedence. The nominal Start/Menu pulse continues to use the original admission and release deadlines.

At watchdog failure the Receiver revokes the owner, captures one bounded checkpoint snapshot, requests communication cancellation and Host termination, and defers diagnostic history. Replacement requires confirmed process exit and a new neutral epoch. Steady-state driver supervision and the 150 ms threshold are unchanged.

## Compact Host evidence

Application-only capture remains opt-in. The existing compact CSV gains two outlier lanes for report completion intervals of at least 50 ms. Their session column carries the output epoch, and the pipe name identifies the Host instance. Join the lanes by instance, epoch, report sequence and selection timestamp A. Timing fields are monotonic microseconds. Sequence fields are integers.

| Lane | A | B | C | D | E | F | G |
| --- | --- | --- | --- | --- | --- | --- | --- |
| HostGapAdmission | Selection | Previous completion | Matching frame read | Mailbox admission | Earliest continuously eligible time supported by this snapshot | Movement spacing deadline | Selected source deadline |
| HostGapWait | Selection | Last wait deadline | Wait entry sample | Wait return sample | Verification complete | Shared mailbox publication return | Previous output sequence |

In the admission row, flags identify the action (2 neutral barrier, 3 button transition, 4 fresh movement, 5 probe). Matching-frame fields are zero if an admission could not be attributed to the selection. Eligibility is reported for matching fresh movement and is bounded by the previous completion, continuous pending time and movement spacing. The wait row's low four flag bits encode wake (0 missing, 1 cancel, 2 input, 3 precise timer, 4 timeout, 5 deadline elapsed before entering). Higher bits encode the last wait reason (0 no wait, 1 idle probe, 2 armed probe, 3 spacing, 4 source deadline, 5 button deadline). A wait can cover only part of the gap. Admission time is sampled after the lease accepts the frame under the state gate. An eligible frame can still be behind an occupied gate or waiting on the operating system. Publication is reported only for the shared mailbox. Pipe fallback still reports verification completion. Pair the rows with `HostCompleted` for submission and readback durations. A zero deadline or timestamp means unavailable or inapplicable. A full recorder export, an overwritten or omitted compact record, or a killed Host can lack this evidence. Coverage reports each lane's omissions and overwrites.

## Application-only USB comparison

1. Keep Android 0.3.60-minimal installed. Use the same direct USB setup, game, settings and background workload for both runs.
2. For each Windows bundle, run `tools/Run-DriveBench-Application-Trace.cmd`. Pair or reconnect and start Android latency recording. Drive for similar active durations, then stop gameplay and stop Android recording before exporting.
3. Close Receiver normally to flush compact CSVs. Retain the Android export and the Receiver and Host CSVs from the Desktop `DriveBench-application-*` folder for each build. Label which run used the original minimal bundle.
4. Compare fresh-update gap rates, all-output completion gaps, and the Receiver and Host timings at those gaps. Keep a record of any interruption you felt. A run without a rare stall cannot establish that the stall has been eliminated.
