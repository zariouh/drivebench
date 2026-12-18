# Automatic controls and Start/Menu

## Optional transmission rates

The TLS welcome retains legacy `inputHz=60` for compatibility. It does not set the sender target. A Receiver supporting high-rate movement advertises `movementRateHints=1` with gameButton 2. Only with that advertisement may Android encode 165 or 200 as a little-endian uint32 at offset 44 of armed V4/V5 input. The additional welcome field `movementRateMax=500` permits 240 and 500 in the same field. A maximum of 240 permits only the former. Unsupported rates send zero. UDP 500 maps to IPC byte 255 and a 1.6 ms ordinary movement floor. With only the original advertisement, a phone selecting 240 Hz sends zero there and the older Host keeps its 6 ms floor. All other rates and unarmed packets keep zero there. The field is authenticated. Unknown values are rejected. V1 remains unchanged.

Only admitted movement carries this scheduling hint to byte 7 of the 40-byte local header, including combined 176-byte frames. Digital-only and disarm records always carry zero. Use the matched Windows package together. Older Hosts reject nonzero reserved bytes. Old Receivers receive zero from new phones and retain their original spacing, so high rates can coalesce.

The Host takes the next ordinary movement floor from the committed movement, including a genuine combined transition. A change cannot shorten an already committed deadline. Digital-only edges preserve it. The floor is 6 ms through 144 Hz, 5 ms at 165 Hz, 4 ms at 200 Hz and 3.2 ms at 240 Hz. This leaves approximately 0.94, 1.06, 1 and 0.97 ms of headroom respectively for 144 through 240 Hz. Exact-period spacing would accumulate small scheduling overruns. Shorter floors would allow more clustered output after jitter. No hint creates movement authority or changes expiry.

## Negotiated digital buttons

TLS hello advertises `gameButton=2` and `digitalButtons=1`. A supporting Receiver
confirms both plus `inputBytes=96` and `digitalInputBytes=180`. V4 remains legal
throughout the session. Missing extension support keeps V4 or the existing V1
fallback. Android's attached cockpit must also opt in to digital input. Standard
continues to send V4 or V1. Truck Simulator can send V5 while the digital input owner is eligible.

The Android input owner publishes the digital heartbeat alongside eligible
driving snapshots. A 50 ms gap retires contacts even if the sender also stalled.
A tap commits on a valid pointer up. A hold entirely between send commits can
pulse at its original down timestamp on ordinary release. Cancel never pulses.
The first D-pad direction owns its axis through contact and the tap rate gate.
A denied opposite contact must lift and press again. The other axis is independent.

The sender captures digital fields into private scratch. At sent-history registration
it checks cancellation under the coordinator lock. An invalidated key is stripped
and the original movement is re-signed without consuming any replacement down.
Global retirement falls back to V4. Already committed UDP cannot be recalled.
The next packet carries release or retirement, backed by independent expiry.

V5 is exactly 180 bytes, little-endian, with V4's bytes 0–71 except version 5.
Offsets 72 and 74 are uint16 held mask and publication age in microseconds.
76 is the uint32 global cancellation generation. 80–107 are fourteen uint16
tap ages. 108–163 are fourteen uint32 contact generations. 164–179 are the
existing 16-byte input HMAC over bytes 0–163. Feedback remains unchanged.
Indexes are ascending XInput bit positions 0–9 and 12–15. Opposing D-pad
directions, reserved bits, a simultaneous tap and hold on one key, or a Menu
hold are invalid. Menu is tap index 4 and shares V4 deduplication and eligibility.
Only Menu may pulse while released under the existing idle safety checks.

Age 65535 means absent. Other tap ages must be below 40000 and publication
ages below 50000. Subtract ages from the packet's original phone send time.
Repeated taps carry the same reconstructed timestamp. Keep per-key timestamps
monotonic across cancellation and profile boundaries. Taps are rate limited
individually at 120 ms. Retransmission is bounded by freshness, with no delivery
guarantee under complete loss. No acknowledgement or new socket is introduced.

Contact serials start at zero. Each deliberate hold down advances to the next
odd serial. Release/cancellation advances to the next even serial. Never reuse a
press serial to resume an expired hold. A cancellation of a pending tap also
advances its key serial and removes the tap. A global boundary clears all actions.
Advance the global serial on global cancellation, epoch change and re-entry from
Standard. The first fresh V4 following V5 withdraws extended state. Maintain all
serials for the entire authenticated session, including while V4 is selected.
Only forward unsigned deltas 1 through 2^31−1 advance a serial. Older or
ambiguous serials cannot assert buttons. Packet ordering also applies across
formats. A new authenticated session starts with cleared state and fresh gestures.
Only genuine input-owner publications can renew held levels. Repeat sends of
the same publication cannot extend its deadline.

### Matched local Host

`game-buttons-v3` accepts the legacy 40-byte frames plus 176-byte V5 frames.
Legacy launch contracts reject V5. Read exactly 40 bytes first and then the
136-byte extension only after checking the negotiated version and kind.
Byte 6 is 3 for combined armed movement or 4 for digital-only (unarmed, zero
axes). Only combined frames can enter movement admission. The normal header
still carries the IPC sequence, frame selection time, deadline and output epoch.

| Offset | Little-endian field |
|---|---|
| 40 | uint64 digital revision |
| 48 | int64 absolute held deadline, Windows Stopwatch ticks |
| 56, 58, 60, 62 | uint16 held, pulse, cancellation and fresh hold-down masks |
| 64–175 | fourteen int64 absolute first-submission deadlines, zero when absent |

The writer copies borrowed updates under its existing gate. Levels replace,
cancellations clear the affected pending actions, then new edges merge.
The sole writer encodes pending digital state at the pre-write commit point.
No separate movement sequence is acknowledged for a digital-only update.
Hold expiry, including expiry during a delayed IPC read, requires a new down
edge. A cancellation and a new press may share a frame. The Host reports an
up edge first if necessary. It rechecks pending deadlines at submission commit.
The existing source lease, neutral barriers and watchdog remain independent.
DBS1 and DBS4 retain their meanings. DBS5 stores the complete mixed Xbox mask
at offsets 32–33 of the same 40-byte status. All buttons participate in neutral
checks and exact XInput verification.

## USB transport, Android 0.3.59 and Receiver 0.3.35

USB uses the same TLS control framing, pairing certificate and credentials, session keys, clock exchange, UDP input/feedback and output deadlines. USB QR invitations add `&link=usb`. The client sends `"link":"usb"` in the TLS hello. The USB Receiver requires it and replies with the same field in the challenge and welcome. The USB client requires confirmation. Wi-Fi invitations and optional-field handling remain compatible with older Wi-Fi builds.

In IPv6 link-local mode the QR omits the Windows zone identifier. Each endpoint adds its own USB interface scope to the local and peer addresses. Android checks the connected TCP and UDP scope. Windows requires a peer on the bound link-local scope. Linux 4.14 already binds scoped IPv6 sockets to their network interface during [bind](https://github.com/torvalds/linux/blob/v4.14/net/ipv6/af_inet6.c), [TCP connect](https://github.com/torvalds/linux/blob/v4.14/net/ipv6/tcp_ipv6.c), and [UDP connect](https://github.com/torvalds/linux/blob/v4.14/net/ipv6/datagram.c). Link-local addresses have no routed path to the public network.

For IPv4, Android selects one UP USB interface whose subnet contains the Receiver. A public Android Network is used only if it advertises USB and matches the selected interface and address. Otherwise, Android 10 and later use kernel `SO_BINDTOIFINDEX` on both sockets. Windows listens only on the USB adapter's IPv4 address and uses Winsock `IP_UNICAST_IF` and `IP_IFLIST`. Packet admission, clock checks and source leases apply unchanged. Adapter disappearance ends the affected session.

Android Wi-Fi uses the existing `ConnectivityManager` selection. Android tethering provisions a downstream interface using the [platform IP server](https://android.googlesource.com/platform/packages/modules/Connectivity/+/refs/heads/main/Tethering/src/android/net/ip/IpServer.java). That interface need not appear as an app-selectable `Network`. `TRANSPORT_USB` alone would miss this case. IPv4 pinning failed with `ENOPROTOOPT` before TCP connect on the first physical test. IPv6 link-local avoids the unavailable option. Using only the IPv4 source address or reversing the TCP connection does not enforce interface selection. Legacy `SO_BINDTODEVICE` may require privileges and Android exposes no public string-valued socket setter. Public product information does not establish how Monect binds its sockets. Windows uses the documented [Winsock interface filter options](https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-ip-socket-options). The alternative Android Open Accessory route would need an accessory-mode host protocol, Windows device driver access and custom USB framing. ADB port forwarding requires debugging authorization and does not preserve the UDP path. [Android accessory overview](https://source.android.com/docs/core/interaction/accessories/aoa)

The sections below describe earlier protocol behavior and are retained as history.

Current Android and Windows Receiver releases negotiate `automaticControls=1` over authenticated TLS. The phone waits for a new foreground snapshot, synchronized clocks, current-epoch neutral feedback, and ready PC output. Gyro mode also requires a fresh measured pose within the calibrated neutral region for a new generation. The phone sends one Arm command with the expected Receiver epoch. The Receiver checks that epoch and the existing independent clock, neutral-input, and Host readiness rules. A grant starts a new control generation. Same-epoch readiness denials require new proof before a bounded retry. An unexpected epoch change or terminal fault ends the affected session. Released Host replacement keeps the network epoch and clears the Receiver’s neutral admission proof. The new Host must acknowledge its own neutral epoch and the Receiver must admit fresh neutral input before it can grant Arm. A TLS Stop command remains available internally to acknowledge neutral output during focus, calibration, and mode transitions.

Peers negotiate dedicated Start/Menu with `gameButton=2`. A missing or unsupported button capability uses the existing 88-byte input format for motion. This includes Android 0.3.51's `gameButton=1` Xbox X capability. The 96-byte `DRC1` input version 4 carries foreground flag 64 and the original monotonic tap timestamp at offset 72. The HMAC covers bytes 0–79. Retired v2 and v3 button frames fail decoding. Receiver and Host use the matching `game-start-v2` launch contract and version 4 button commands. A pressed status uses `DBS4`. Start/Menu uses a 72 ms bounded pulse alongside the current axes, with exact XInput readback mask `0x0010`. Turning the pulse off clears the digital bits.

Input packet freshness remains 40 ms. Source deadlines, motion cadence, sender priority, the fixed neutral recovery window, and the independent Host watchdog keep their existing limits. Home, app switching, and screen-off keep the TLS session alive. Removing the task ends the session. Saved trust survives teardown. Historical protocol records below describe their original versions.

> Historical candidate: Receiver/Host/Core0.3.10 + Android0.3.8, capability4. The approved active source hold is200ms, negotiated as sourceHoldUs=200000 and enforced by all three PC layers. The40ms packet admission/50ms producer-sensor/100ms neutral-proof limits and150ms independent Host-progress watchdog remain separate. Read HOLD_0310.md for the authoritative current behavior; historical100ms active-hold references below are superseded.

# Historical recovery policy — Receiver0.3.9 / Android0.3.7

Negotiate `recovery=3`, `recoveryWindowUs=1000000` and `recoveryPolicy="fresh-progress-v1"`. TLS ACKs carry monotonic `recoveries`, incremented only after successful fresh authenticated post-challenge armed admission with Host neutral readiness. That counter can prove a missed intermediate recovery. A new challenge or repeated ACK alone never extends recovery. Stop and pending cancellation win over late progress.

A continuous interruption has one second of eligibility while output is neutral. A successful fresh-source recovery ends that episode; the next interruption starts its own bounded episode. The old first-glitch timer and500ms healthy-reset policy are removed. Original100ms source/output,40ms packet,50ms producer/sensor, conservative clock and150ms independent Host-progress rules remain. Android's delayed return feedback is diagnostic while its actual source producer stays fresh; it does not request Suspend. Fresh acknowledged neutral feedback remains required for initial manual Resume. Lifecycle, Stop, clock and hard driver faults preserve their rules.

Binary packet layouts and send rates are unchanged. No heartbeat, timestamp laundering, longer active hold, or delayed Stop is added. The session-scoped Windows request is detailed in RECOVERY_039.md. Older version-specific notes below are historical where they conflict with this section.

# Historical recovery policy extension0.3.8 / Android0.3.6

Negotiate recovery=2 plus recoveryWindowUs=1000000 and recoveryStableUs=500000 in welcome; mismatched peers are rejected. The88-byte input/80-byte status layouts and original active-source/age limits remain unchanged. New recovery state notifications are event driven; no heartbeat or source renewal. Earlier300ms/capability1 text below is historical.

# Historical protocol extension — Receiver0.3.7 / Android0.3.5

Both peers must advertise `recovery=1` at hello/welcome. The 88-byte input / 80-byte authenticated status layouts and original timing limits remain. Input flag32 means recoverable temporary neutral; flag16 remains deliberate Stop. Status flag16 means Recovering; flag32 means rejected input. A rejected-input status echoes actual handled packet timestamps, never renews source freshness, and cannot establish neutral proof. Recovering changes network epoch, requires a genuine post-challenge input-owner publication plus a NEW acknowledged neutral Host epoch, and retains original intent only within the300ms/500ms bounded policy described in WIRELESS_RECOVERY_037.md. Earlier manual-Resume-after-every-expiry rules below are historical; explicit Stop/cancellation/hard failures remain latched.

# DriveBench Wi-Fi protocol 1 — implemented in 0.3.0

Historical candidate: Android Preview0.3.4 + PC Receiver0.3.5. This is the implemented transport contract. Earlier release-specific notes are historical; existing App/Host0.1.0 local records remain distinct.

## Pairing and trust

The PC user selects a private IPv4 adapter. TCP/TLS binds only to that address on 49174; UDP binds to it on 49173. The UI reports port collisions. There is no broadcast discovery, port forwarding or cloud service.

A PC-opened 60-second QR window contains a private IPv4 address, TCP port, protocol version, SHA-256 fingerprint of the original installation certificate, and a 256-bit random single-use bootstrap token. Its URI is `drivebench://pair?v=1&host=…&port=…&pin=…&token=…`. Parsing rejects duplicate/unknown fields, public addresses, malformed pins/tokens, oversized text and unsupported versions. The URI is not exported as an Android deep link; it is accepted only through the non-exported scanner or explicit paste dialog.

Android uses platform TLS 1.2/1.3, checking the current leaf dates and the pinned installation identity. It does not install a trusted root or accept arbitrary certificates. The bootstrap token is presented only inside this pinned TLS channel; the PC user approves the requesting phone. Authentication connections and record sizes are bounded. A second phone cannot take over an active session.

The original P-256 identity remains in the Windows protected store. Its DER hash remains the discovery, QR, enrollment and reconnect pin. At TLS admission within an hour of expiry or later, the Receiver issues a current self-signed leaf with the same key. Its URI SAN carries urn:drivebench:anchor: followed by the hex original public DER. Android 0.3.72 verifies that exact DER pin, public-key equality and the leaf signature. An expired anchor is data only and cannot be used as a TLS leaf. Earlier clients require updating before maintenance. Windows Schannel requires the imported private key to use temporary per-user OS key storage; the Windows path deliberately avoids EphemeralKeySet. The app installs no certificate into the system trusted-root store. Normal certificate disposal releases the temporary key; abrupt process/OS cleanup has not been qualified. See Microsoft's SslStream ephemeral-key troubleshooting guidance: https://learn.microsoft.com/dotnet/core/extensions/sslstream-troubleshooting#handshake-failed-with-ephemeral-keys .

After approval, the PC consumes the bootstrap token, supplies an in-memory reconnect credential, and generates a fresh nonzero 63-bit session ID plus independent 256-bit HMAC keys for each UDP direction. Reconnect credentials are held only in application memory, not persisted to disk. Every reconnect has fresh traffic keys/session state and starts unarmed. New pairing revokes the old credential. Persistent remembered devices and OS-protected long-term credentials are deferred.

## Reliable control records

Each TLS record has a **two-byte unsigned big-endian byte length**, then UTF-8 JSON. Allowed lengths are 2–4096 bytes. The PC limits JSON depth to 8. Readers require complete records; there is one control reader/writer per connection.

1. Phone hello: version, bootstrap/reconnect token, reconnect flag and model name.
2. PC welcome: protocol version, optional receiverVersion (0.3.5 in this receiver), session ID, UDP port, two 32-byte keys encoded as Base64, reconnect credential, input/status sizes 88/80, input rate 60, UI/sensor health thresholds 50,000 microseconds.
3. PC sends a `tick` with its PC send time. Phone replies with receive/send times and its latest command/request ID/mode. PC returns an `ack` with authoritative epoch, armed/sync/output-ready flags, driver type, processed request ID and reason.
4. The first eight clock exchanges use a nominal 5 ms spacing; later exchanges use 100 ms. Each ongoing request has a 2-second timeout. UDP expiry remains the faster release mechanism.

Commands are `none`, `stop` and `arm`, deduplicated by increasing request ID. Arming requires valid clock confidence, eight synchronization exchanges, fresh neutral authenticated UDP, output-host idle/readiness and a deliberate phone Resume. The receiver grants a new epoch. An arm acknowledgment invalidates all earlier phone contacts through a new local arm generation; Android must publish a fresh snapshot before armed transmission begins. Failed arm attempts do not repeat automatically.

## Input UDP: 88 bytes

All UDP multi-byte fields are **little-endian**. No native structure is copied directly. The adopted DRC1 layout matches the blueprint:

| Offset | Bytes | Field |
| --- | --- | --- |
| 0 | 4 | ASCII DRC1 |
| 4 | 1 | Version 1 |
| 5 | 1 | Type 1 |
| 6 | 2 | Flags |
| 8 | 8 | Session ID |
| 16 | 8 | Increasing input sequence |
| 24 | 8 | Phone send time, elapsed-realtime microseconds |
| 32 | 8 | Steering sample/state publication time |
| 40 | 4 | Receiver-authorized control epoch |
| 44 | 4 | Buttons, zero in this release |
| 48 | 2 | Steering, signed -32767 through 32767 |
| 50 | 6 | Other stick axes, zero |
| 56 | 2 | Brake, unsigned 0–65535 |
| 58 | 2 | Throttle, unsigned 0–65535 |
| 60 | 4 | Sensor age in microseconds, zero in touch mode |
| 64 | 4 | UI producer-health age in microseconds |
| 68 | 4 | Reserved, zero |
| 72 | 16 | HMAC-SHA-256 of bytes 0–71, truncated to 16 bytes |

Flags: 1 Armed; 2 UI healthy; 4 Sensor healthy; 8 Gyro mode; 16 Stop requested. Unsupported bits/fields are rejected. Unarmed/Stop packets contain neutral controls. The receiver binds a UDP source endpoint only after authenticated fresh neutral proof from the TLS peer's IP. Rebinding requires reconnect. Sequence/session/epoch checks reject replay and obsolete traffic. Analog trigger values are scaled with rounding to the backend's 8-bit triggers. Button/event transmission is deferred.

The sender retains one immutable UI snapshot, constructs a full-state packet at the selected target with bounded processing compensation above 60 Hz, and never queues old snapshots or retransmits old input. UI health is a real main-loop publication timestamp; it is not synthesized by the sender thread. Gyro health additionally requires calibration and fresh sensor timestamps. Camera analysis is confined to pairing and uses CameraX's keep-latest backpressure.

## Clock and source freshness

Android uses elapsed-realtime microseconds. PC uses monotonic Stopwatch-derived microseconds. For a PC-initiated four-timestamp exchange P1/A2/A3/P4, offset PC-minus-phone is `((P1-A2)+(P4-A3))/2`; network/serialization round-trip duration is `(P4-P1)-(A3-A2)`.

Only samples with a nonnegative adjusted RTT of at most 18 ms are candidates. Uncertainty starts at half that RTT plus a 1 ms endpoint margin, then grows by an explicit **500 ppm policy allowance**, which is not a measured device drift specification. Since Receiver0.3.5, compatible new offset intervals are intersected with the previous interval expanded by the existing drift allowance. Precise evidence is no longer discarded for a noisier sample every three seconds. Disjoint intervals invalidate confidence; out-of-order observations are ignored. Confidence requires uncertainty at most 10 ms and a sample no older than 10 seconds. This is a conservative admission policy, not an assertion of symmetric paths or a measured one-way latency.

Packets must have a conservative sender-age upper bound at most 40 ms and no implausibly future source time. UI and gyro source ages must each be at most 50 ms when used. The output deadline is the earlier of admission decision time plus 200 ms and the earliest admitted source time mapped conservatively into PC time plus 200 ms. Thus receiver/IPC activity cannot extend the original sample's life.

An expired lease is checked **before** accepting the next packet. Expiry increments the authoritative epoch and latches unarmed output. Fresh but increasing packets in the old epoch cannot revive throttle. Resume requires fresh neutral proof and an explicit new arm request.

## UDP status: 80 bytes

Type 2 status uses DRC1/version headers and the independent PC-to-phone key. Its little-endian fields are flags at 6, session at 8, feedback sequence at 16, echoed input sequence at 24, echoed phone send time at 32, PC receive/send times at 40/48, last backend-applied network sequence at 56, and a 16-byte HMAC over bytes 0–63 at 64. Status flags: 1 armed; 2 output ready; 4 stale/fault; 8 sync valid. Status uses a nominal 25 ms attempt interval for both ordinary feedback and paused neutral proof to the bound authenticated endpoint. Since Receiver 0.3.2, a separate paced worker sends status from a capacity-one latest-status channel; the input receive loop never waits for a feedback send. Status is timestamped/authenticated at send, and pending work is canceled with its session. Android checks the HMAC/session/increasing feedback sequence and requires recent feedback before Resume; since Android0.3.7 a feedback gap over150ms during driving displays a link-health warning without suspending fresh forward input. Backend-applied status is not proof that a game rendered input.

## Output ownership

The WPF receiver owns networking and supervises a **separate existing Host process**. HostConnection passes 40-byte movement or negotiated 176-byte extended records through the existing current-user-only pipe. Local sequence-to-network-sequence mapping connects HostStatus completion to network feedback. Since Receiver 0.3.1, an accepted sample wakes the output pump immediately through a coalescing signal. The pump coalesces pending movement and sends a selected network sequence at most once, preserving its absolute deadline; it waits for new input or expiry while armed and does not timer-replay held input. Idle neutral epoch handshakes remain at a nominal 16 ms cadence. A 25 ms supervisor watches actual Host completion progress, with the existing nominal 150 ms failure threshold. The independent Host enforces absolute source expiry, rate-specific ordinary movement spacing and approximately 40 ms probes. The Receiver separately checks input safety every 10 ms.

Stop, TLS EOF, UDP/source expiry, phone cancellation/focus loss, lifecycle pause, Wi-Fi network loss, mode/settings changes and output faults release input. Backgrounding withdraws interactive authority while a foreground service maintains the connection. Eligible restoration is automatic after the required safety checks. The current brake-priority control assist intentionally suppresses held throttle; independent simultaneous pedals in LFS's combined DirectInput profile remain unsupported.

## Historical verification boundary

Independent Python golden vectors are checked by Kotlin/C#. C# tests exercise real loopback TCP/TLS/UDP and an in-memory output adapter. The actual new pipe bridge is built and has optional Windows integration checks, but the Linux build host denies AF_UNIX sockets used by named pipes; those checks did not pass locally. A provided Windows CI workflow runs them when a repository is created. No remote CI run, physical Android-to-Windows session, native rendering, real-driver crash cleanup, latency distribution or battery measurement is claimed. See NETWORK_BUILD_VERIFICATION.md.

UDP payloads are authenticated, not encrypted. Control/setup is encrypted by TLS. A supported production driver strategy, persistent pairing, reliable button events, IPv6/discovery and polished telemetry remain future milestones.


## Android 0.3.1 compatibility note

The wire contract, keys, arming authority and Windows Receiver 0.3.0 are unchanged. Android now selects a framework-visible Wi-Fi network independently of the default route and monitors Wi-Fi availability directly. Pairing errors/stages remain visible and disconnected local Resume is disabled. See ANDROID_031_BUILD_VERIFICATION.md for the observed defect and regression evidence.

## Receiver0.3.4 output recovery (no wire change)

A latched input fault has presentation precedence over temporary neutral-readiness status. Output recovery requires released network admission and1second persistent unavailability; the existing UI timer drives a single-flight policy. At most2 automatic replacements until30seconds observed healthy state reset the budget. Startup/replacement waits for fresh neutral acknowledgement; pairing persists and new explicit Resume is mandatory. Recovery timers do not change input freshness/expiry. Shutdown forbids new attempts.

## Android0.3.4 local coordination (wire unchanged)

A single production coordinator owns Paused/StopPending/ArmPending/Driving, command ACKs, epochs and contact generation. Resume requires acknowledged unarmed output plus a current-epoch authenticated neutral-probe echo with original phone send time within100ms. A128-entry transmitted-plan map bounds correlation; repeated/old echoes cannot renew proof. Pending ACK wait2s and matching-frame wait50ms do not renew active input or change PC lease limits. Socket I/O stays outside state locks. Wi-Fi low-latency request is scoped to foreground+connected API29+, released with lifecycle; platform effect unverified. Timing uses original echo phone time and same-domain PC residence, never a fabricated one-way latency. Receiver0.3.4 remains compatible and unchanged.

## Current constraint: no new heartbeat

The user explicitly excludes a periodic network heartbeat. Receiver0.3.5 preserves the original admission-driven status producer and separate bounded send worker. No fake input or repeated neutral packet renews active source freshness. Android0.3.4 already holds WIFI_MODE_FULL_LOW_LATENCY only while foreground+connected and releases it on background/disconnect/destruction. The user report confirms held, not physical activation. See WIFI_LOCK_REVIEW_2026-11-01.md.

### Temporary gyro posture release (capability 1)

Peers opt in with `posture: 1` in the authenticated hello/welcome exchange,
alongside automatic controls. Legacy peers use ordinary Stop and Arm.

`posture-stop` carries the currently armed gyro epoch in the existing TLS
command frame. Receiver checks the current session, request order, clock,
Host readiness and epoch. It releases output, advances the epoch, and reports
`postureSuspended` in the acknowledgement. The released state has no
freshness-recovery countdown. The ordinary session and clock checks continue.

Input flag 0x80 is reserved for negotiated posture proof. The authenticated
packet uses the acknowledged released epoch and carries a fresh gyro source
with zero controller output and no button gesture. Admission checks packet age,
ordering, session and the post-release source boundary. A newer neutral
heartbeat without the marker withdraws pending proof. Accepted posture
packets use the protected zero-output feedback lane. The phone tracks their
echoes separately from physical-neutral evidence.

`posture-arm` uses the released epoch. Receiver requires a current posture
suspension, fresh admitted posture evidence and the existing Host neutral
barrier. An accepted grant advances the epoch again. The phone waits for the
authenticated grant and publishes a fresh snapshot in the new generation.
No driving input is inferred from the zero-output proof packet. Stop, output
replacement, lost clock confidence and session teardown remove the exception.
Phone lifecycle and calibration changes send ordinary Stop. Re-flattening
while a grant is in flight cancels it with ordinary Stop and returns to the
normal activation contract. A later confirmed active gyro session can start
another posture suspension.
