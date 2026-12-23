# Windows execution in 0.4.0

## Native development path

For new experimental work follow the [native development and verification guide](../native/README.md). The three processes have separate responsibilities.

1. WPF selects the transport and settings, presents pairing, brokers protected credentials, supervises the listener and displays periodic status. An old preview cannot authorize movement. UI responsiveness is not a source of freshness.
2. The Rust Receiver authenticates the phone, owns TLS and UDP workers, checks input, maintains the digital and movement mailboxes, tracks completion by generation and enforces progress. The managed relay is confined to the comparison harness.
3. A separate Rust Host receives framed commands over private inherited pipes. One output worker owns the controller, services neutral and digital deadlines, submits the latest eligible movement immediately and checks XInput after every submission. A separate status path returns completed output. Keep driver calls out of the network workers.

The Receiver assigns the Windows child to a kill-on-close Job before sending the startup gate. Each generation starts with new state and must prove neutral before driving. Process exit and worker teardown precede replacement. After two automatic replacements, the authenticated connection can remain idle awaiting explicit retry. Loss of authority or a terminal session fault still takes precedence. Never start the fallback alongside a live native controller.

Startup waits for the assigned XInput slot and checks neutral before arming. The initial enumeration signature has a bounded startup-only alignment path. The Receiver timestamps its first neutral command after a completed idle observation. Losing a Host while waiting invalidates proof without advancing the phone epoch. Losing active authority still withdraws input. A replacement cannot inherit the old proof. See [physical results and remaining deployment risks](NATIVE-USB-AUDIT.md).

## Independent C# reference

The following sections describe the managed configuration and its preparation requirements.

The x64 launcher starts the WPF Receiver. The Receiver authenticates the phone, admits fresh input and supervises one Controller Host. The Host alone writes the virtual controller and verifies output through XInput.

## Startup

Keep Receiver tiering disabled and Host tiering at its normal setting with upfront optimization of the output loop. Prepare the receive handler and digital admission dependencies before bind. Prepare the IPC writer, native event, status preview reader, extended frame reader and neutral controller path before driving. The portable package uses non-composite ReadyToRun for the Receiver assembly only. Startup troubleshooting reports milestones, preparation outcome and failure details.

## Driving and safety

- The socket reader and admission worker share a bounded ring. Check authentication, endpoint, epoch, packet age, source deadline and movement authority before forwarding input. TLS control framing reuses buffers and falls back to normal JSON handling for changed or unrecognized acknowledgements.
- The dedicated Windows pipe writer uses an auto-reset event with cancellation wake. The mailbox owns the state and coalesces redundant notifications. Asynchronous streams remain available for non-Windows and in-process fixtures.
- The Host selects fresh movement immediately when available. Retain priority for mandatory neutral barriers and digital transitions. An expired lease cannot be renewed by a delayed worker. Absolute source and button deadlines retain high-resolution waits with managed fallback. Idle output probes remain approximately 40 ms apart.
- The status mailbox publishes completed work. The worker checkpoint reports liveness and execution phase. Both are operational shared memory. Neither an incoming packet nor an uncompleted driver call counts as verified output. Keep the 150 ms watchdog and confirm previous Host exit before replacement.
- The Receiver reuses drawing resources and percentage labels. Minimized windows suspend visual updates while the controller pipeline continues. Restoration uses the prepared preview view. Connection and controller errors remain available through Diagnostics.

See the [wire contract](../WIFI_PROTOCOL.md) and [focused checks](../VERIFICATION.md). The [experiment notes](https://github.com/zariouh/drivebench/blob/6d533d2a23172ae70e23e8f0ee7100c9e5971ddb/docs/DB11-PRECISION.md) contain earlier measurements and limitations.
