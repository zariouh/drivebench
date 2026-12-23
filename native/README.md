# Native Windows development

Use the Rust path for new experimental features. Keep the [ownership boundaries](../docs/WINDOWS-ARCHITECTURE.md) and compare behavior against the independent managed build. Use a separate branch for feature work.

From the repository root on Windows x64 with the SDK from global.json and stable Rust, build the development configuration in PowerShell.

```powershell
cargo build --release --locked --bins --manifest-path native/Cargo.toml
$engine = (Resolve-Path native/target/release/native-receiver.exe).Path
dotnet build src/DriveBench.Receiver -c Release -p:RestoreLockedMode=true -p:NativeExperiment=true "-p:NativeEnginePath=$engine"
```

Rebuild WPF after changing the engine. It pins the executable hash and copies it beside the Receiver. For the C# fallback omit both native properties and use separate clean outputs. Never mix the two builds. The [Windows workflow](../.github/workflows/native-windows.yml) uses disposable credentials and dry targets. See [integrated behavior and limitations](#integrated-phase-4-experiment) below. Earlier design and phase notes are historical.

Based on stable 98f4b3f. The default executable is the offline compatibility harness. The separate native-receiver executable supports the dry Host probe and a persistent supervised listener. WPF selects the latter only in the explicit experimental build. The zero key belongs only to generated fixtures. Never install this as the Host.

## Reproduce

Run from native with .NET 10 and stable Rust. Keep generated vectors outside the checkout.

```sh
dotnet build ../src/DriveBench.Host -c Release
dotnet run --project oracle -c Release -- /tmp/drivebench-oracle.bin
cargo run --release --locked -- /tmp/drivebench-oracle.bin
cargo build --release --locked --bins
dotnet oracle/bin/Release/net10.0/Oracle.dll --trust
# Linux with the default Cargo output directory
dotnet oracle/bin/Release/net10.0/Oracle.dll --probe target/release/native-receiver ../src/DriveBench.Host/bin/Release/net10.0-windows/DriveBench.Host
dotnet oracle/bin/Release/net10.0/Oracle.dll --listener target/release/native-receiver ../src/DriveBench.Host/bin/Release/net10.0-windows/DriveBench.Host
dotnet oracle/bin/Release/net10.0/Oracle.dll --listener target/release/native-receiver direct
cargo test --release --locked --tests -- --nocapture
cargo check --locked --target x86_64-pc-windows-gnu
```

Oracle uses the unchanged Transport decoder. Each version contributes one base frame, every one-bit payload mutation signed again, a bit corruption at each byte without resigning and five rate hints. Compare acceptance and accepted analog axes. This does not compare every digital field or all sequences. The independent holds checks use the V5 A contact. The socket case freezes logical time and blocks a mock writer while a dedicated reader admits a burst. Its one-slot mailbox is suitable for analog state only. Do not let replacement discard neutral barriers, cancels, tap edges or contact identities.

## Design decision (historical)

Keep WPF responsible for UI and supervision. Use a separately supervised native session engine and a killable controller process. One Rust binary could implement both roles. Start by keeping the existing Host behind the current pipe protocol as the differential reference. In stable, ReceiveWorker separates socket draining from admission, HostConnection coalesces movement with a native event and PendingDigital preserves transitions. HostFrameReader and OutputLoop own lease expiry and neutral priority. Preserve the completed-status mailbox, watchdog and worker checkpoints. A single process with separate threads cannot retire a wedged submission independently while maintaining authenticated session supervision.

PadConnectReceiver 0c77258 uses vigem-client and an Xbox360Wired target. Virtual-Gamepad bd48f68 isolates synchronous calls behind a backend and probes startup neutral. The pinned 0.1.4 client reuses a per-target event for overlapped requests. Plugin, wait_ready, update and unplug can block. The crate is pre-1.0 and its unstable notification feature is unnecessary here. Audit its unsafe dependency code and failure paths before enabling attachment. The Windows boundary uses windows-sys for XInput and an owned auto-reset event. Reading a slot alone does not prove target identity. Preserve stable startup proof, mismatch classification, slot ownership and verification retry rules before using this adapter.

Historical DB-11 evidence at 6d533d2 puts two stalls of 46.534 and 18.543 ms inside submission brackets. Reusing the event cannot exclude kernel or scheduling delays. WPF restoration and GC overlap motivate process isolation. No packet keys or raw authenticated stream are reconstructed from timing exports.

## Phase 1 plan (historical)

1. Implement bounded TLS control framing, pinned identity, existing protected trust store interoperability, one-use invitations, saved reconnect, USB binding and negotiated session secrets. Keep these outside the UDP worker. Evaluate rustls with an established provider against Android TLS and the Windows key store. Never export trust secrets to the UI.
2. Port ClockModel including validity, uncertainty and drift. The shadow gate takes an externally supplied integer lower bound and assumes a preauthorized epoch. It retires on expiry. It cannot grant, resume or rearm. Match neutral proof, fault ordering, posture, feedback, digital generation and V4/V5 switching, Menu replay, tap windows and PendingDigital against C# traces. Drive expiry independently during silence.
3. Use a dedicated ingress ring, single mailbox writer and absolute deadlines through IPC. Preallocate, load libraries, create events and prepare verified neutral before granting authority. Retain immediate movement selection, digital timers and the independent 150 ms completed-output watchdog. Never accept a stale neutral completion (8659a55). Confirm previous process exit and controller retirement before replacement. Preserve job containment on supervisor death.
4. Differential tests must cover full authenticated session and controller traces, blocked reads and writes, startup failure and disconnect races. The current child test only checks kill and reap semantics. No live WPF, Windows driver or XInput verification is claimed. The decoder timing loop includes malformed frames and different crypto providers. It is not a controller latency benchmark. No steady-state allocation guarantee has been measured for Rust.

## Phase 2 experimental Receiver (historical checkpoint)

Run the oracle in Release first. The integration checks launch the compiled oracle as a separate process. Windows GNU cross-checks also need a compatible C compiler for ring. No driver is attached. Treat the test certificate and synthetic trust records as disposable.

- control.rs uses rustls streams and 2-byte big-endian framing with a 4096 byte cap. Android auth 2 enrollment uses one-use tokens. Reconnect binds the challenge to the certificate digest, device and nonce. Trust.restore accepts the Devices portion of trusted version 2 data. It expects the installation owner to have verified the identity and protected storage.
- receiver.rs applies intersected PC-minus-phone intervals with 500 ppm uncertainty growth, the eight-sample gate, source and packet age limits, neutral proof, epoch ordering, posture, recovery and watchdog decisions. Holds are edge-owned. Movement and digital deadlines are absolute.
- pipeline.rs runs control and connected UDP workers. ipc.rs emits DBI1 frames, coalesces movement and preserves a pending neutral before later input. The Windows writer uses an owned event. Linux fixtures use a bounded channel. Initialization and scheduling of dedicated workers remain the responsibility of the embedding supervisor.
- oracle/HostCheck.cs compiles the original HostFrameReader and OutputLoop with a test clock, replaces Windows pipes with framed standard input and uses a fake backend. The Rust test observes neutral, steering 1234 and throttle 255 with Xbox A, release with both axes unchanged, then neutral. This is wire and logic compatibility, not a launched production Host.

### Evidence

The 69-step differential fixture compares acceptance, epoch, deadline, armed and recovery flags against C# Admission. The 2910-frame decoder corpus and 14 focused tests passed on Linux. In one short optimized run on 23280 mixed valid and invalid decodes C# took 59.75 ms and Rust 5.18 ms. Providers, runtime and key preparation differ. The two loops are not measurements of USB or Windows controller latency. C# reported zero current-thread managed bytes for decoding. stats_alloc reported zero Rust allocator calls for 1000 prebuilt V5 admissions and IPC encodes in 398 us. Socket, TLS, feedback, worker scheduling, driver, OS allocations and other processes are outside that measurement.

Retain verification after every report. Existing physical DB-11 Host prefix data from 121214 and 121343, paired by the precision.py backend_parts checks and restricted to armed completions, produced 19910 and 20284 observation brackets. Median/P99/max in microseconds were 28/45/333 and 29/46/300. Even removing a complete typical observation saves about 0.03 ms of serialized work at most for that report. Periodic verification creates an unobserved interval for mismatch and identity changes. It also requires separate freshness tracking for observed and submitted reports. These data provide no case for changing that policy.

## Phase 3 supervised Receiver (reference path)

From native, build the Windows native-receiver binary with Cargo and supply its absolute path as NativeEnginePath to the Receiver project with -p:NativeExperiment=true -p:NativeEnginePath=PATH. Use a trusted local build. MSBuild embeds the SHA-256 and copies the binary. The supervisor checks it before providing credentials. This binds the binary to the local build and does not replace publisher signing. The default configuration retains the original C# listener.

The WPF app selects and revalidates the adapter, presents invitations and brokers the existing installation identity and trusted phone records through TrustedDeviceStore. This keeps Windows DPAPI and the existing store format in one place. The Rust child handles scoped TCP/UDP, TLS, authentication, admission, deadlines and feedback across successive connections. A dedicated managed worker relays fixed frames to OutputSlot without dispatching through the UI. It can still pause during managed runtime suspension. The C# Host remains the only live controller owner. Its existing status mailbox, output watchdog, retirement, immediate injection and continuous XInput checks remain in force. Rust's direct Host connection is confined to the dry probe.

The replacement path withdraws authority and fences old publications until the neutral barrier is acknowledged. A new arm requires fresh input. A child exit disarms independently of UI refresh. WPF coordinates listener restart after revalidating the adapter. A restart does not recover old authority.

### Automated evidence

Linux loopback exercised the real adapter, Rust listener and C# dry Host with temporary credentials, enrollment and reconnect, V5 handbrake down/up with concurrent axes, terminal disconnect, replacement, stale epoch rejection, fresh rearm and forced Receiver exit. A separate stopped-process fixture exercised Host timeout and retirement. These checks simulate phone and driver behavior. The decoder corpus matched acceptance and analog reports across 2,910 cases. All 25 Rust tests passed, including status consistency and verification checks.

Two prepared 1,000-frame fixtures observed zero recurring allocations in the Rust V5 ring through feedback queue and the managed adapter respectively. The fixtures exclude actual driver execution, live kernel I/O, TLS, process-wide runtime activity and contention. Decoder timings are synthetic and cannot establish end-to-end performance.

### Open gates

* Cross-compilation and hash verification succeeded. Windows WPF execution, existing DPAPI records, real USB/Wi-Fi adapter changes, Windows process containment, native mailbox/pipe behavior and driver retirement remain unverified. Linux dry runs cannot establish physical neutralization. The rustls ring provider emits a deprecation warning.
* Keep the C# Host reference. Verify the Windows-specific paths under automation and assess the managed relay under runtime suspension before moving controller ownership.

## Phase 4 initial dry Host (historical checkpoint)

The experimental C# bridge now terminates the connection on local sequence exhaustion. The old synthetic test assumed that a wrapped zero could enter the acknowledgment map. Zero is reserved, and the real Host rejects any sequence no greater than the last one. Numeric and FIFO eviction agree for all legal frames. The new test reaches the final legal frame and verifies that no wrapped write starts. The Rust writer already used checked addition. Both retain strict replay rejection.

### Ownership and safety

* In the Phase 3 listener, NativeReceiver.Binary decodes and validates relay frames, checks session, sequence, absolute deadlines and replacement fences, forwards digital cancellation or movement to OutputSlot, and returns readiness, completion and applied sequence to Rust. HostConnection owns mapping, IPC, completed status, watchdogs and retirement. These managed dependencies remain in the reference listener.
* The separate Phase 4 path uses Pipeline.run_native_dry with inherited private pipes between two Rust processes. It shares Receiver admission, coalescing, sequence history, feedback and supervision with the C# dry Host path. The credential broker participates in session establishment only. The independent controller reader validates DBI1, orders epochs and consumes digital edges. The sole output worker selects the latest movement, prioritizes neutral barriers and services independent deadlines. Status writes use a separate worker and bounded latest slot. An input disconnect requires neutral. The Receiver monitors completed progress independently and reaps the child before returning.
* On Windows, output waits use an auto-reset event and a precreated high-resolution timer with timed event fallback. The Windows backend accepts an already identified Xbox360Wired target. Pinned vigem-client 0.1.4 reuses the target's event across update calls. The adapter checks every successful submission with XInput and distinguishes mismatch from unavailable readback. The executable accepts only --dry-run. No hardware attachment or live automatic fallback is enabled.
* The target architecture leaves only presentation, pairing/configuration, and process supervision in WPF. Before live cutover, connect that control plane to the direct path with independent status delivery, secure target ownership, confirmed device retirement and bounded automatic replacement. A killed process or simulated neutral is insufficient evidence for device removal. Keep the C# reference separately selectable and avoid simultaneous target ownership.

### Reproduction and limits

After the builds above, run the process-only startup probe from native on Linux with the default Cargo output directory.

```sh
dotnet oracle/bin/Release/net10.0/Oracle.dll --rust-probe target/release/native-receiver target/release/native-host
```

The native_host_authentication test additionally exercises signed UDP movement through a Rust session and child Host, including applied feedback. host_process runs a shared trace against both dry Hosts. The stopped-process tests use Linux SIGSTOP. The allocation fixture covers prepared buffers through Host admission and selection, excluding live IPC and driver calls.

## Integrated Phase 4 experiment

NativeExperiment=true selects the native listener and a dedicated controller process launched from the same hash-bound executable. The default build remains the independent C# implementation. The standalone native-host fixture remains dry-only. WPF selects the dry child for its injected test configuration. The experimental interactive Windows path selects the ViGEm child after authentication, before authorizing driving. No controller is attached while waiting for the first phone.

Rust owns movement admission, IPC, applied-sequence mapping, driver submission, continuous readback and progress enforcement. The presentation channel carries periodic status, observed XInput values, process identity and supervisory requests. A delayed presentation reply cannot grant or extend driving authority. WPF retains the protected credential broker and listener lifecycle. The original managed relay is used only by the comparison harness.

One generation owns both private pipes. On failure the supervisor withdraws input, retires the old process and joins the workers before reusing a fresh history. Two automatic replacements are spaced by a one-second recovery delay. Thirty seconds of sustained progress restores the retry budget. After exhaustion the listener can keep the session authenticated without output authority until a retry request. A replacement must establish fresh readiness and neutral proof. Terminal watchdog or connection faults can still end the session. Windows uses a kill-on-close Job and an independent parent watch. Process exit alone does not prove physical device retirement. The Windows driver path remains experimental. The two USB sessions show attachment and real matched readback. Stale-device cleanup under driver failure remains unverified.

The direct integration test uses the oracle --listener command with direct as its last argument. It kills three dry Host generations, checks bounded replacement and explicit retry, rejects stale authority, verifies fresh rearming and then kills the Receiver. The comparison test takes a C# dry Host path instead.

The native-windows.yml workflow runs on pushes to experiment/native-rust-engine only, with read-only repository permissions. It exercises disposable Windows trust, WPF listener startup, the reference named pipe, supervised processes and simulated recovery. It installs no driver and uploads no binaries. Hosted runner timings are unsuitable for latency claims.

### Audit and deployment limits

- The Windows child needs the parent startup signal before it can attach. The Host prepares its target and submits neutral before activation. WPF distinguishes waiting for a phone, preparation, recovery and exhausted retries. It discards stale readback and reports failures separately from phone connectivity.
- Keep platform calls in `src/windows.rs`. Review handle lifetimes, outstanding overlapped operations, target ownership and Job cleanup whenever changing these boundaries. The legacy shared mapping and managed relay are reference paths. A process exit confirms retirement of the writer. A stalled kernel call or lingering virtual device cannot be ruled out by that observation.
- The [local X360 subset of vigem-client 0.1.4](vendor/vigem-client/PATCHES.md) checks event creation and reuses one event per target. The Host waits for completion only on pending requests. Attachment scans at most 32 serials. Plugin, readiness, submission and cleanup may block. The native path fails closed on unavailable or mismatched readback. It does not reproduce the managed warning and retry policy for every transient readback failure. Verify driver support, slot attribution, retirement and verification timing before deployment. Review the rustls ring provider deprecation and dependency advisories before release.
- Prepared movement fixtures count heap allocations through admission and output selection. Their results exclude live driver calls, OS scheduling, TLS control JSON, startup and replacement. Control serialization uses a bounded buffer and constructs acknowledgements outside the admission lock. Keep preparation ahead of activation and allocation checks separate from timing tests.
- See the [physical results and Android audit](../docs/NATIVE-USB-AUDIT.md). Synthetic and hosted Windows dry runs establish no USB latency or game response. Keep the native path experimental.

### Optional DB-11 packet timing

In Windows Diagnostics select **Start recording** before connecting. Disconnect to finalize the Receiver and Host CSVs in one DB11 ZIP under `%LOCALAPPDATA%\DriveBench\Recordings`. Wait for **Saved** before exiting WPF. Android Advanced has an independent **Start capture**, **Stop capture** and **Export latency CSV** workflow. Export before starting another capture or exiting the app.

Only the experimental WPF project includes the native broker. Android enables the recorder in the non-debuggable previewRelease variant. Capture is opt-in. Neither the normal managed configuration nor Android release starts a recorder. No ETW, elevation, raw datagrams, keys or device identifiers are needed. The dedicated Host timing extension is private to the two instances of the same pinned binary. Do not mix builds.

The main prefix retains 49,152 observations per movement lane and 4,096 clock exchanges. Percentiles must use common, complete windows. Check the following fields before interpreting missing evidence.

- HostSubmit A is the submission start shared with HostCompleted A. B is the verification start, C–F are axes and buttons, G is entry to the driver client, and flags use the managed ActionKind order. HostCompleted D preserves selection, E is the status ordinal per Host, and G is the driver client return. Only verified real outputs qualify. Missing ordinals contribute to `db11-native-coalesced` independently of capacity. This detects holes between observed statuses, not unseen trailing completions after a crash.
- `db11-coverage` counts attempted and saved prefix rows, including optional rows. `db11-native-omitted` counts observations outside each prefix. Selected observations can still appear in the independent `db11-tail` reserve, so do not sum these losses. Each native lane has room for 512 exceptional observations. A 5 ms gap, 2 ms work bracket, observed transition or ordinal skip can qualify in the relevant lane. The last field holds the preceding timestamp when available. `db11-tail-coverage` reports attempted and retained reserve rows.
- Android reserves 256 long callback deliveries and 512 exceptional sends and pacing records per lane. `db11-tail-pub` and `db11-tail-pace` follow the original layouts. `db11-tail-send` appends the preceding socket entry and steering source in microseconds. These sparse records support incident review by publication or session and sequence. Never combine them with prefix percentiles or assume a complete cross-device chain.
- `db11-connection` stamps are PC monotonic microseconds. Acceptance through authentication includes TLS, pairing and any approval wait. First UDP denotes the first packet reaching admission. First output and first fresh output are completed Host timestamps. An absent stage means it was not observed.
- On Windows `db11-cpu` is process kernel plus user time and elapsed time in microseconds. Receiver sampling spans prepared capture through the end of supervision, excluding export. Host CPU sums available child lifetimes with elapsed time from spawn through retirement. Neither includes WPF. The official analyzer reports percent of one logical processor. Missing process-time readings are unavailable, never inferred as zero.
