# Windows Receiver 0.3.1 — immediate input forwarding

**Date:** 31 October 2026, Africa/Casablanca. **Compatible phone:** delivered Android Preview 0.3.3, unchanged. **Observed fault:** PC HostConnection source deadline expired, after successful pairing/UDP setup. Physical cause below that deadline and the effect of this PC update remain unconfirmed.

## Implementation

HostConnection now uses a bounded, coalescing wake signal and one latest report. Accepted input and explicit disarm wake the writer without waiting for the previous fixed 16 ms tick. Each accepted network sequence is written once while armed; there is no timer replay to renew stale input. The pump waits for changed input or its absolute source deadline and re-checks time after writes. Idle neutral epoch handshakes remain periodic. Named-pipe encoding, existing Host/driver implementation and clock/age/epoch/authentication policies stay compatible.

The input loop samples its processing time after acquiring the receiver lock and authenticating. This avoids accepting a packet with a stale pre-lock timestamp. Clock deadline checks now expose a rejection category while keeping their numerical admission policy. The receiver freezes processing-gap/rejection details into expiry messages; a late bridge interruption cannot replace a previously recorded, more specific input fault. Diagnostics contain no payloads or keys. They measure application processing, not kernel/NIC arrival time, and cannot prove radio packet loss.

The absolute source limit stays 100 ms, UI/sensor 50 ms, packet admission 40 ms, feedback 150 ms, and output-host progress supervision 150 ms. Manual Resume/fresh contacts remain required after a real expiry. No driver-signing or firewall security is disabled. No claim is made that this alone fixes a genuine long Wi-Fi/CPU gap.

## Actual verification

| Check | Result |
| --- | --- |
| Transport + network test build | PASS; zero warnings/errors |
| Network checks | PASS: 37 checks, including original 29 and 8 new bridge/diagnostic checks |
| New bridge integration | Real HostConnection pump/status/supervisor over actual TCP loopback duplex stream using real InputLease/InputFrame/HostStatus; neutral handshake, one send per held network state, source deadline preservation, silence expiry/new neutral epoch, explicit disarm wake all passed |
| New diagnostic checks | Handled-UDP versus valid-input gaps, specific rejection category, captured-phone reason length, packet-age rejection classification passed |
| Core checks | PASS: 21, including replay/reorder, original deadlines, expiry-before-accept and neutral output |
| Live TLS/UDP loopback | PASS as part of network suite: authenticated pairing, second-client rejection, clock, held throttle, silence expiry, no held-input revival, EOF, reconnect/new session and consumed-token rejection |
| Windows Receiver publish | PASS: win-x64, self-contained, WPF, version 0.3.1 |
| Existing output Host publish | PASS: win-x64, self-contained, unchanged Host implementation/version 0.1.0 |
| Actual separate process / named-pipe check on build host | BLOCKED: SocketException (13), Permission denied, at NamedPipeClientStream.ConnectAsync; optional run exits 134 after its earlier loopback checks. This is a Linux environment restriction, not a Windows pass or a new user-PC fault. |
| Package PE/dependencies | Receiver.exe and Host.exe are PE x64; .NET runtime 10.0.14; merged shared files identical except deliberate WPF WindowsBase.dll retention; ViGEm client DLL byte-identical to original working Windows package |
| Actual Windows native pipe/driver/game behavior of 0.3.1 | NOT OBSERVED |
| New latency distribution or recurring-pause resolution | NOT PROVEN |

The tests do not establish a numeric Windows forwarding latency. They verify event-driven forwarding and non-replay/source-expiry behavior in the exercised environment. The new stream attachment seam is internal to the Transport assembly and exposed to the test assembly; production still creates the current-user-only named pipe and separate output process.

## Package and reproducibility

Pinned .NET SDK 10.0.403 / runtime 10.0.14, QRCoder 1.8.1, Nefarius.ViGEm.Client 1.21.256. Successful local commands use single-node MSBuild, node reuse off and shared compilation off; the first dotnet-run build attempt emitted only a generic failure, then an explicit single-node build succeeded. No GitHub repo/Actions run was created or claimed.

Full ZIP: **drivebench-wifi-windows-x64-0.3.1.zip**, with root-level program files, required notices, RECEIVER_031.md and SHA256SUMS.txt. ZIP CRC, per-file digests and architecture are validated after staging. The dated source checkpoint includes this verification and actual logs under verification/wifi-0.3.1, without build outputs or private keys.

Install by copying the complete new files into the existing receiver folder after closing it, preserving the Receiver.exe path and firewall permission. Use the existing phone 0.3.3 and installed driver. See RECEIVER_031.md. No old PC/LFS diagnostic round is requested.
