# DriveBench0.3.7 physical run and recovery correction — 2 November 2026

Sources: user-pasted Android0.3.5 connection details; attached DriveBench-receiver-timing(2).log; screenshots1000051302.png/1000051301.png. The screenshots show the same latched causes with WAITING/RESUME; their duration is unknown, so they do not prove a permanent button deadlock. Raw text is retained in verification/recovery-0.3.8. Existing uploaded screenshots are not duplicated.

The first candidate did not solve the manual-pausing problem. Android reports four completed automatic recoveries and five automatic latched pauses, plus one separate deliberate Connection-menu stop. The user is uncertain whether frequency improved; no controlled improvement estimate is supported.

| Observation | Meaning |
| --- | --- |
| Four Automatically recovered entries | Automatic fresh-input recovery works in real use in some cases |
| PC hard latches ~514ms and~391ms after initial recoverable transitions | A subsequent interruption is being judged against the original expired episode budget |
| Recovery budget300ms, healthy reset500ms in shipped source | There is an interval after recovery where the budget has ended but cannot yet be reset by healthy input; a second short gap then latches by construction |
| Phone RECOVERING timeout308ms after suspension; feedback gap394ms, UI age6ms, feedback age65ms | The prototype budget also leaves too little time for delayed feedback/challenge completion; it is not evidence that the input producer remained frozen |
| Another timeout with385ms maximum feedback gap, latest feedback age14ms | Feedback had returned but the recovery coordination could still time out; a recent returned packet alone does not establish source/Host eligibility |
| PC max queue0.772ms, max total admission work8.010ms, overflow0 | No100ms stall is recorded in these measured downstream stages; pre-read delivery remains outside these measurements |
| Fault snapshots have both workers alive; final snapshot workersFalse/False | The final report was taken after shutdown; it is not evidence of dead receive workers during faults |
| Final PC recovery counters0 after phone reports4 | Current-session counters are lost when the session closes; diagnostic defect, not proof of failed recoveries |

Primary PC recoverable starts are12:17:16.871742,12:18:16.970136,12:19:16.880159,12:20:16.767942 and12:21:16.996874 UTC. Their spacings are60.098394,59.910023,59.887784 and60.228931 seconds. There is also a separate intermediate event at12:17:42.193054. The roughly one-minute recurrence warrants later investigation of periodic network/system activity. This log alone does not identify Windows scanning, a radio/driver, Android, an AP or a specific timer as the cause. No new NIC/over-air trace is supplied in this run.

## Implemented correction

Matched **Android Preview0.3.6/code9 + PC Receiver0.3.8** use a negotiated one-second bounded recovery episode and500ms healthy-input reset. This is time to regain eligible current input while output is neutral. The independent active-source/Host cutoff remains100ms; packet40ms, producer/sensor50ms and feedback/Host-progress150ms detection bounds remain. First genuinely fresh authenticated post-challenge input can recover immediately after the Host confirms its new neutral epoch. There is no one-second active-input hold, cached timestamp refresh or heartbeat.

The recovery budget now outlasts the healthy-reset period, and covers the observed385–394ms feedback gaps plus coordination margin. It still cannot be extended by neutral/status/Suspend traffic or repeated short grants without sustained valid input. It is a measured-evidence-informed prototype bound, not a guarantee for every outage.

A coalesced event notification wakes the existing TLS control loop on real receiver state changes, reducing avoidable wait for its normal100ms polling interval. No extra periodic heartbeat is introduced. Lifetime recovery counters survive session closure; bounded event snapshots record challenge epoch, state and remaining budget, and record completed recoveries. Paused UI text no longer repeats Tap Resume or tells the user to press it while that action is disabled.

## Verification boundary

A new deterministic514ms clustered-interruption regression fails against the shipped0.3.7 Admission implementation before the correction; its failing output is retained. New tests cover the second fresh recovery,500ms healthy reset, one-second exhaustion under flapping, a real authenticated420ms unusable-source gap staying neutral then recovering, fresh producer/challenge requirements, unchanged independent Host neutralization, Stop races and retained counters. Android reproduces the frozen308ms/65ms-returned-feedback condition without manually latching, while stale cached snapshots still cannot drive.

Actual final build/check/package results are in RECOVERY_038_BUILD_VERIFICATION.md. The new candidate needs ordinary physical Wi-Fi driving validation. The upstream periodic interruption is not claimed fixed, and brief neutral dips under the unchanged100ms cutoff can remain.
