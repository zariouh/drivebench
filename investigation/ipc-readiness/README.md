# Windows IPC execution readiness

The two workflows run only on the investigation branch. Neither packages nor publishes a release.

## Native WPF check

The WPF fixture uses the published Phase 9 ReadyToRun Receiver assembly, Core and Host. It verifies the downloaded ZIP and the identity of CoreCLR, hostfxr, hostpolicy and System.Private.CoreLib in the fixture. The warmup leg swaps only Transport for the investigation build without detailed IPC instrumentation. The native WPF dispatcher, connection preparation, authenticated admission and Host replacement run in both legs. The fixture uses a local authenticated peer and a dry-run controller. Its activation marker records when the test grants permission to request ordinary activation. It is not the exact first output timestamp.

## Headless matched replay

The WPF-independent harness uses the real OutputSlot, Transport workers, native IPC, Host reader and output loop. The base and warm candidate are the same diagnostic-build files. The control legs set `DRIVEBENCH_TRACE_SKIP_IPC_WARMUP=1`, which only exists in diagnostic builds. All legs use the same Android 0.3.68 Kotlin JVM peer and target 120 Hz. Each leg starts fresh Receiver, Host and peer processes. The peer warms disarmed for 10 seconds, then requests activation in the marked measurement window. Startup and first-use samples are retained in full. The follow-up analysis also reports native stages after the first eviction through the end of the measurement. `ready-cold` adds ETW and `ready-steady` captures the matched sustained window without ETW. `ready-overhead` runs warmup in all three legs and switches only the detailed CSV capture off, on, and off. Compact diagnostics remain enabled throughout.

`startup.csv` and `launch-tick.txt` use the common Windows QPC domain. The launch timestamp is immediately before the PowerShell process-start call. The neutral timestamp marks completion of the harness's normal readiness wait. It is not equivalent to the first visible WPF frame or to physical controller verification. The first arm timestamp reported by the analysis is selection of the first traced armed IPC frame. It includes the peer launch, pairing and warm-up sequence.

Find the first insertion at armed write index 0 and the first eviction at armed write index 128, verifying the epoch is unchanged. Match Receiver and Host by pipe identity, epoch, frame and the associated authenticated UDP sequence. Compare JIT start/load to the write and preparation brackets on the same process and OS thread. The warmup must finish before the first armed write and before the neutral readiness wait completes. The native reader can already be pending when the writer selects its frame. An interval across the pipe APIs includes scheduling and has no independent measure of kernel pipe transfer.

Recordings describe a Windows guest, loopback network, JVM peer and dry-run backend. The native Windows IPC and scheduling observations cover those workers. Physical USB, Android ART, ViGEm and XInput are outside the fixture. The [IPC boundary schema](../ipc-boundaries/README.md) defines caps and missing evidence. Keep the detailed recorder opt-in. Capture only when individual events and stages need to be correlated.
