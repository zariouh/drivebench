# DriveBench Receiver 0.3.6 — dedicated UDP ingestion

Android stays **0.3.4**. Receiver 0.3.6 is a candidate Windows update; physical pause improvement has not been established.

## Install and run

1. Close the previous receiver. Extract the entire `drivebench-wifi-windows-x64-0.3.6.zip` into a NEW folder; open DriveBench.Receiver.exe from there. Verify the window says **0.3.6**. Keep the old folder for rollback.
2. Pair the phone normally, tap Resume and drive for about two minutes. Keep the same connection and settings for comparison.
3. After a pause, copy Android Connection details and attach **DriveBench-receiver-timing.log** from the PC Desktop. The receiver saves this automatically after faults; closing the receiver also saves the final report. If you already run the capture companion, its ZIP remains useful, but no new capture utility is required.

## Implementation

- A real dedicated synchronous socket thread requests AboveNormal priority. Its receive path has no shared receiver/Host locks, authentication, output publication or file writes. The OS can still delay this thread; no hard real-time guarantee is made.
- A second dedicated thread performs authentication/admission/output publication. Existing shared-state locks remain in this processing stage to preserve ordering with TLS Stop/Resume and the watchdog.
- Preallocated16-slot single-producer/single-consumer buffer,88bytes per slot, release/acquire publication. The consumer copies each slot before releasing it. When full, newly read datagrams are discarded with an overflow counter; there is no unbounded queue or producer wait. This does not authenticate traffic at ingestion; all accepted input must pass the original full validation in the consumer. Overflow can cause safe expiry under overload.
- Freshness uses original phone sample/send timestamps and the actual post-lock/authentication processing time. Socket-arrival time is diagnostic only. No old packet becomes fresh because it was read into memory, and no heartbeat/neutral packet renews active input.
- Closing the socket unblocks the read, wakes the consumer, and joins completion before worker-owned synchronization resources are released. An in-flight synchronous processing call must finish before completion. If receiver task shutdown exceeds2seconds, it reports failure rather than dispose resources under a live worker.

## Timing report

The report contains bounded last16 stop/fault snapshots, UTC and PC-monotonic time, cumulative received/invalid-size/overflow counts, queue occupancy, socket-read age, maximum queue wait/work/gate/authentication/admission/output durations and the current processing stage/elapsed time. Maxima cover the receiver lifetime, including prior sessions; frozen fault snapshots preserve event context. GC collection counts are context, not evidence of a GC pause. The report contains no keys, addresses or raw input payloads. It is captured in memory at faults and saved off the receive threads; no per-packet disk logging.

Socket-read timestamps are application timestamps after ReceiveFrom returns, not NIC or radio timestamps. Gate/auth/output times are separately measured; OS/socket scheduling before return still needs NIC correlation. New faults preserve the existing phone reason text/protocol, while the Desktop report supplies more detail.

## Validation

76 network checks pass, including actual TLS/UDP loopback, production Host bridge over an in-memory duplex stream, outgoing-feedback stall isolation, stale/auth/epoch/Resume protections and8new worker checks plus live timing snapshot verification. New checks deliberately block admission while socket ingress continues, overflow the fixed ring, verify FIFO/copy ownership, inject malformed/oversized datagrams, reject a140ms-delayed originally fresh packet, retain in-flight resources at stop, and unblock idle reads on shutdown.21Core checks pass. Windows self-contained publish is verified; tested Transport assembly equals packaged assembly. Core/Host/Android source unchanged. Native Windows UI/driver/game execution remains pending.

An optional separate-process named-pipe test was attempted but not qualified: this Linux environment rejects Unix-domain socket creation, and only the existing win-x64 Host publish was present. The production bridge tests over a duplex stream passed; do not claim native Windows pipe qualification from them.

## Limits

The matched capture proved delays between NIC observation and receiver processing but did not prove ThreadPool starvation specifically. This candidate removes avoidable dependency on ThreadPool receive/admission continuations and captures stage timing. It cannot promise to fix GC, kernel/driver stalls or incoming Wi-Fi buffering/bursts. All100ms source/Host,40ms packet-age,50msUI/sensor and150msfeedback/progress limits, authentication, epochs and deliberate Resume remain unchanged. Automatic output recovery remains as0.3.5.
