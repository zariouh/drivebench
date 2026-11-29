# DriveBench Windows receiver 0.3.1

Use **Android Preview 0.3.3** with this PC update. The phone APK and installed ViGEm driver are reused.

## What the report established

The user's 0.3.3 report completed TLS pairing and UDP setup, then recorded **PC: Fresh phone input stopped — tap Resume**. Screenshot `1000051207.png` (Library `libfile_291270a85d548191b7886ee9371fb42e`) shows Touch mode and an active PC Wi-Fi connection. That exact text originates in **HostConnection.Pump** when its last accepted input's absolute source deadline expires. It does not establish whether there was a radio/network delay, receiver scheduling delay, rejected packets or an output forwarding delay.

## Update

- Accepted input now wakes the output writer immediately. The bridge keeps one latest state and coalesces wakeups, rather than waiting for a fixed 16 ms forwarding tick.
- A held report is sent once per accepted network sequence, rather than replayed on a timer. While armed, the writer waits for a new state, an explicit release or the existing source deadline. Re-check time after writes so a slow write cannot postpone its own expiration check by another wait.
- Disarm wakes the writer immediately. Idle neutral epoch handshakes continue at a bounded cadence. The separate output host's watchdog and driver code remain unchanged.
- Expiry reasons now include the gap since authenticated UDP was handled, the gap since valid input was admitted, and the last rejection category. The bridge's own expiry also reports deadline overshoot. These are application processing times; they do not measure NIC arrival time or prove packet loss. Phone Preview 0.3.3 retains this reason in its existing pause history.
- Sample packet freshness after acquiring the receiver lock and authenticating, avoiding a stale pre-lock processing timestamp. Keep an earlier specific input fault when a later output callback arrives.

The **100 ms original-source deadline**, 50 ms phone freshness, 40 ms packet age admission, clock confidence, authentication, epochs and explicit Resume remain required. No source timestamp is renewed by a heartbeat. This update removes a concrete forwarding delay; it is **not a claim that the user's recurring pause is physically fixed**. A genuine gap or PC scheduling stall can still release input.

## Install

1. Close the running PC receiver.
2. Extract **drivebench-wifi-windows-x64-0.3.1.zip**, then copy its files into the **existing receiver folder**, replacing the previous files. Keep `DriveBench.Receiver.exe` at the same path so its existing Windows Firewall rule still applies. Do not mix only selected DLLs from the two packages.
3. Open that folder's **DriveBench.Receiver.exe**. The window title must show **0.3.1**. Start receiver and generate/scan a fresh QR from **DriveBench Preview 0.3.3**. Approve and Resume.
4. Drive normally. If it pauses, copy the retained phone **Connection → Connection details** report; it now carries receiver timing details where available.

The complete self-contained Windows x64 package includes the required managed/native client libraries and license notices. It installs no new driver. See **RECEIVER_031_BUILD_VERIFICATION.md** for actual build and test evidence and its limits.
