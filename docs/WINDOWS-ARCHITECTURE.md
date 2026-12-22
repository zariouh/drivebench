# Windows execution in 0.4.0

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
