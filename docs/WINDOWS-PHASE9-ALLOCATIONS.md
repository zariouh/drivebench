# Phase 9 Windows allocation audit

The accepted baseline is the Receiver-only ReadyToRun Phase 8C package at
`a0b3b65f4d71daad7744b2fcd0bcb14565d6f84a`. Phase 8D produced an investigation and no
different shipping source. Phase 9 keeps that narrow compilation policy. Only
the Receiver gains newly generated ReadyToRun code. Host remains 0.3.34
with its original source and default tiering. Receiver remains tiering-disabled
and .NET stays at 10.0.14. The output path and wire protocol continue to work
with Android 0.3.67. Android was outside the build and source changes.

## Allocation inventory

| Stage | Baseline | Phase 9 and allocations that remain |
| --- | --- | --- |
| Socket reception and receive scratch | Reused payload array. Each read started with a new endpoint, and .NET's ref-EndPoint API creates a socket address and materializes a returned IP endpoint. | Single receiver-thread SocketAddress and payload array. The span/socket-address overload passes their storage to the socket PAL. Warm success under the ordinary Windows path has no explicit per-read managed allocation in the inspected managed implementation. Exceptions, socket telemetry and native work are separate. |
| Source IP, port and USB scope | New IP endpoint and associated address state could pass through the ring on every packet. | Copy a value snapshot of the address bytes, family, scope and port. TCP establishes the authoritative address. The first eligible UDP source pins the port and produces one serialized reply address for that session. Padding and IPv6 flow labels are excluded from identity. Invalid size/address stays outside the ring. |
| Ingress publication and consumption | Sixteen slots, each with owned payload storage, plus reused exact-length consumer buffers. | Same ownership, byte copies, ordering and overflow. Source identity crosses both queue boundaries by value. The producer never lends its socket buffer to the consumer or waits for admission. |
| Packet authentication, decoding and signing | SHA-256 HMAC returned a managed digest array on each auth or sign. Packet fields and reports were values. | Use a 32-byte stack destination, fixed-time comparison of the existing 16-byte tag and explicit digest clearing. .NET 10's Windows pseudo-handle backend calls BCryptHash directly. A legacy BCrypt safe-handle fallback, cryptographic exceptions and native allocations are separate. |
| Admission, timing and authority | Accepted input, clock calculations, epoch/sequence/freshness checks and button decisions used values and fixed reason strings. Recovery transitions or faults can allocate strings and exceptions. | Same contract and transition diagnostics. No added per-packet collection, delegate, task or snapshot object. TLS control messages, trust and key establishment, session replacement and renewal still allocate. |
| OutputSlot and Receiver IPC writer | OutputSlot publishes values under its existing gate. Writer maintains an already bounded 128-frame mapping and reuses one frame encoding buffer. Native pipe waits/overlapped operations use worker-owned resources. | No change to movement IPC, framing, cancellation, neutral acknowledgment, deadlines or mappings. Managed async fallback and fault paths can allocate. |
| Host native reader and movement loop | Each dedicated reader uses a fixed frame buffer and admits value frames. The output loop has preallocated wait handles, value decisions and reports. | No avoidable allocation found in the ordinary DriveBench Host application path. Host source unchanged. Runtime wait caches can initialize on first use. |
| ViGEm report and XInput | ViGEm.NET 1.21.256 resets a value report and submits the blittable XUSB value struct to native code. XInput reads a blittable state through a cached delegate. ViGEm feedback notifications allocate event args when notifications arrive. | Keep the backend and notification behavior. Native library and driver allocations are outside this managed audit. |
| Host completion and supervision | Shared mailbox publishes a value status. Receiver takes a bounded verification history; copying history for exports allocates. On Windows the periodic live process check used Process.HasExited, whose fallback duplicates a process handle and creates managed wrappers. | Supervision uses the existing Process-owned handle for a zero-time wait, with Process.HasExited retained as the fallback and for exceptional/retirement paths. The process stays owned until the worker exits. Cadence and watchdog are unchanged. |
| Feedback selection and deadline wait | The scheduler keeps bounded value candidates for ordinary and protected proof traffic. The timer and wait handles are worker-owned. | Same attempts, epoch, generation, freshness and proof priorities. Existing cancellation registrations may initialize or use runtime resources. |
| Feedback encoding and send | A new 80-byte status buffer plus an HMAC array per reply. Native destination serialization was cached. Managed endpoint overloads could serialize destinations repeatedly. | One worker-owned 80-byte buffer, with all bytes written on each encode. The worker clears its copied key immediately after encoding. A serialized session destination is reused in native and managed sends. Native completion/cancel drain and managed await prevent reuse while I/O is outstanding. |
| Compact recording and presentation | Disabled recorder suppressed sample construction where applicable. Compact recording updates preallocated counters, histograms and exceptional evidence lanes. WPF repeated string formatting even for unchanged displayed text. | Same diagnostic coverage, export format and full-trace gating. Avoid repeated connected-label construction and use stack formatting for preview labels until their visible text changes. WPF retained property updates, periodic view snapshots, adapter monitoring, TLS control traffic, export and uncommon failures can still allocate. |

These are source findings and bounded contracts for specific operations.
They do not establish zero managed allocation on every thread, zero native
allocation, a process-wide GC rate, reduced latency or an explanation for prior
latency spikes. At nominal rates, eliminating one transient per input removes
up to 432,000 instances per driving hour at 120 Hz, and eliminating one per
feedback send removes up to approximately 144,000 at 40 Hz. These are counts
derived from the target message rates. Actual traffic and GC behavior vary.

## Verification and hardware follow-up

The functional gate covers real IPv4 and IPv6 loopback ingress, wrong UDP
ports with valid session authentication, link-local scope serialization,
queue ownership, wraparound and retirement, a standard HMAC vector, wire byte
layout with a dirty reused buffer, protected neutral/posture proof, replay
and epoch behavior, feedback failure and retirement, IPC framing, source expiry,
watchdog and Stage 8 activation. The bounded allocation check records bytes
allocated on the calling thread while invoking 16 warmed synchronous status
writes, input verifications and status verifications. Physical USB link-local
routing and real ViGEm/XInput remain hardware checks. A native UDP send that is
still pending at cancellation depends on the OS; the cancellation-drain
implementation is retained. Functional and packaging suites do not run
throughput, latency, soak, stress or profiling experiments.

For physical validation, extract the entire ZIP separately, keep Android
0.3.67, and use normal DriveBench.exe with the remembered USB connection.
Pair or reconnect, drive at 120 Hz, exercise neutral and nonzero posture
restoration, confirm that released pedals require a new gesture, and check
Start/Menu, disconnect and reconnect. Inspect compact Windows and Android
recordings if you wish to characterize behavior. Session changes, controller
recovery and export can still allocate. GC counters do not establish the cause
of a timing interruption.

For rollback, close Phase 9 and run DriveBench.exe from a separate extraction
of the exact accepted [Phase 8C ReadyToRun package](https://github.com/zariouh/drivebench/releases/download/windows-phase8c-receiver-v0.3.52/DriveBench-Windows-Receiver-0.3.52-Host-0.3.34-Receiver-ReadyToRun-Experiment-x64.zip).
Keep pairing and settings in place.
