# Android Driving Controller: Architectural Blueprint and Development Plan

**Prepared for Munir · 28 October 2026 · Architecture revision 1.0**

**Status:** implementation blueprint, not a built or benchmarked system. This document contains no application code, scripts, manifests, or workflow implementations. Packet layouts, mathematical relationships, diagrams, and acceptance criteria are specifications for later development.

**Product objective:** turn an Android phone into a comfortable, responsive local PC driving controller, with landscape touch steering and gyro steering, true analog pedals, predictable recovery, and no requirement to install Android Studio on the user's PC.

**Working platform assumption:** Android phone plus Windows 11 x64 PC on the same trusted home LAN. The user's exact phone, Windows build, router, and first game have not been confirmed. Windows 10, Windows ARM64, other desktop systems, and additional games require separate qualification; they are not silently included in the initial support promise.

**Reading rule:** sourced platform facts are identified with numbered references. Everything labeled a requirement, initial parameter, design decision, or acceptance target is a proposed engineering choice that must be implemented and tested. No latency or compatibility result is claimed here.

## PART 1: The Pre-Mortem & Strategic Analysis

### 1.1 Executive pre-mortem: assume the project failed

The likely failed product looks impressive in a preview but sometimes holds the accelerator after a connection problem, feels delayed during braking, installs a driver that current Windows blocks, or silently sends stale gyro values while the phone is busy. A polished interface cannot compensate for those failures.

The project must retire its risks in this order:

1. Prove a supportable Windows controller-emulation backend works on the actual PC and game.
2. Prove controller inputs return to neutral when components stop, hang, or disappear.
3. Establish an authenticated, measurable local transport with bounded queues and freshness checks.
4. Prove sensor and touch capture remain responsive under realistic load.
5. Compare the control schemes through actual driving.
6. Expand visual polish and feature scope only after those gates pass.

The first success criterion is an actual game responding correctly to locally generated analog input. The first Android success criterion is verified sensor/touch behavior on a physical phone. Neither an emulator nor a moving onscreen wheel proves the complete product.

### 1.2 Correcting two dangerous premises

#### TCP does not universally fail for gaming

TCP can work well on a clean LAN. Its reliable, ordered byte stream is nevertheless a poor default for rapidly superseded controller state: when an earlier segment is missing, later stream data waits for ordered delivery. Application writes can also accumulate behind congestion. Disabling Nagle's algorithm can change small-write behavior; it does not remove retransmission ordering or application backlog. These follow from TCP's transport semantics. [S01]

**Decision:** send time-sensitive driving snapshots over UDP. Use a separate TLS-protected TCP connection for pairing, session setup, capability negotiation, configuration, clock synchronization, and explicit arm/disarm commands.

#### UDP cannot guarantee zero-perceptible lag

UDP does not eliminate Wi-Fi contention, radio retransmissions, operating-system scheduling, sensor acquisition delay, garbage collection, driver delay, or the game's input/rendering cycle. Wi-Fi can still suffer head-of-line-like delay below the transport layer. A PC using Ethernet improves the test topology by removing one wireless hop, but does not make the remaining hop deterministic.

**Promise:** target low, measured latency and graceful failure. Never advertise guaranteed zero latency or universal imperceptibility. UDP also supplies neither authentication nor congestion control by itself. [S02]

### 1.3 Failure register and mandatory countermeasures

| Failure | What the player experiences | Root cause | Mandatory prevention | Evidence required |
| --- | --- | --- | --- | --- |
| Historical inputs replay after a stall | Car turns through old positions | Unbounded queues or reliable stream backlog | Complete snapshots, capacity-one state mailbox, age checks | Stall sender/receiver; old states never reach output |
| Accelerator stays on after Wi-Fi loss | Car continues accelerating | Last report retained indefinitely | Output-host freshness watchdog and disarm latch | Disconnect at full throttle; observe neutral report |
| Sender transmits stale input forever | Good ping, frozen steering | Network worker alive while input producer hangs | Independent UI/sensor health ages | Freeze UI and sensor producer separately |
| Delayed old-session packet takes control | Surprise acceleration after reconnect | Session identity/epoch not enforced | Fresh keys/session on reconnect; PC-owned epoch | Replay old authenticated traffic after reconnect |
| A reordered packet undoes braking | Brake releases for one update | Arrival order treated as command order | Authenticate, then accept strictly newer sequence only | Deliver sequence 100, 102, 101 |
| Gyro drifts or jumps | Straight driving needs continual correction | Raw integration, bad coordinate mapping, recentering mid-corner | Fused relative orientation, explicit calibration | Portrait-native and landscape-native device tests |
| Pedals exchange fingers | Brake finger becomes throttle | Pointer index used as identity | Persistent pointer IDs and per-control ownership | Repeated finger lift/replacement in both orders |
| UI feels smooth but game lags | Nice animation, late car response | Network tied to rendering or excess filtering | Separate clocks/workers; stage timing | Sensor/touch-to-driver timing capture |
| Driver installs but game sees nothing | Controller absent or wrong device type | HID/XInput assumptions or unsupported driver | Test actual backend and actual game first | Independent API verification and in-game bindings |
| Windows blocks kernel component | Installation fails or device stops loading | Signing/policy incompatibility | Verify vendor package on current secured Windows | Secure Boot/Memory Integrity remain enabled |
| Receiver crash leaves stale output | Stuck input despite app closing | Driver lifecycle not qualified | Separate output host plus tested handle-close behavior | Force-terminate each process at full throttle |
| Discovery works but control does not | PC appears, buttons do nothing | TCP allowed, UDP blocked; wrong adapter | Separate control/data probes and adapter diagnostics | Firewall and multi-NIC tests |
| Phone works on Wi-Fi with Internet only | Controller fails on isolated home LAN | Default routing switches to cellular | Select/bind the actual local network | LAN without Internet test |
| Phone heats up and becomes erratic | Latency grows during long sessions | Excess sampling, bright screen, busy waiting | Rate caps, foreground-only capture, thermal measurement | Sustained physical-device session |
| Tiny tap disappears | Gear/button action missed | Press and release both lost between snapshots | Distinguish held state from discrete actions | Defined tap/loss tests before adding gear shifts |
| Braking accidentally resumes throttle | Car surges while exiting brake region | Old throttle value reused | Explicit neutral traversal and new upward action | Gesture-state transition tests |

### 1.4 Network latency and protocol strategy

#### 1.4.1 Driving state is replaceable

Every input datagram carries the complete current controller state. Steering is an absolute normalized axis, not a relative turn increment. Throttle and brake are absolute analog values, not commands to increment/decrement a previous value. Buttons are current held levels, not toggle instructions.

If packet 450 is lost, packet 451 can still be interpreted without it. Retransmitting packet 450 generally provides less value than sending the newest state.

Requirements:

- No acknowledgment wait before transmitting the next input snapshot.
- No retransmission queue for old axis snapshots.
- No packet-per-sensor-callback behavior.
- No frame rendering dependency in the network sender.
- No replay of missed send intervals after a scheduling pause.
- No large interpolation buffer for local controller input.
- No raw quaternions, sensor histories, screen images, or verbose logs in the driving packet.

#### 1.4.2 Latest state wins, but freshness wins over sequence

A newer sequence number is necessary but insufficient. A datagram can be increasing in sequence and still be too old because it sat in a socket queue. It must also have the correct session, current arm epoch, valid input-source health, and an acceptable age bound.

Use a bounded queue at every boundary. Keep one immutable or coherently published latest state between the input engine and sender, and one between UDP validation and output. A consumer replaces old pending work rather than appending.

The receive worker drains available datagrams with a bounded processing budget, validates them, and publishes the newest admissible state. Under an excessive or continuously flooded queue, disarm and report overload; do not spend unlimited time draining while the watchdog starves.

#### 1.4.3 Initial timing profile

| Component | Initial value | Reason and restriction |
| --- | --- | --- |
| Fused orientation request | 100 Hz, requested interval 10,000 microseconds | Suitable starting point; measure actual events |
| Optional higher sensor profile | 200 Hz | Enable only if measured handling benefit justifies power cost |
| Normal input datagrams | 125 Hz, nominal 8 ms period | Bounded cadence, independent of sensor/display rates |
| Lower network profiles | 90 Hz and 60 Hz | Explicit degraded profiles with measured trade-offs |
| PC controller report/watchdog tick | 125 Hz initially | One owner writes the device and checks expiry |
| Receiver feedback | Up to 20 Hz | Health/latency feedback, never an input prerequisite per packet |
| Android visual updates | Up to 60 fps | Network continues independently; no need to redraw on every datagram |
| Connected, unarmed diagnostics | At most 10 Hz input probes | No drive reports; sensors normally off |
| Completely disconnected | No gameplay sampling or input traffic | Discovery only when requested |

Scheduling uses monotonic deadlines. If an 8 ms tick wakes late, send the newest state once and schedule the next future deadline. Do not burst ten obsolete updates to catch up. Both Android and ordinary Windows user-mode code are soft real-time systems; these periods are targets, not guaranteed wake-up deadlines.

#### 1.4.4 Initial latency objectives

Controlled baseline: PC on Ethernet, phone on a nearby uncongested home Wi-Fi network, one controller, no screen streaming.

| Measurement | Initial acceptance objective | Interpretation |
| --- | --- | --- |
| Input capture to successful driver-report submission | p95 at or below 40 ms; p99 at or below 70 ms | End-to-end application path; must be measured |
| Fresh driving datagram age at receiver | Conservative upper bound at or below 40 ms | Operational rejection threshold, not a benchmark claim |
| Clock-offset uncertainty while armed | At or below 10 ms | Larger uncertainty prevents trustworthy freshness decisions |
| Missing fresh state | Neutralize on 100 ms expiry | Plus measured output-worker scheduling delay |
| Watchdog handling under qualified load | Neutral submission within 125 ms of last admissible state | Test target, not a hard OS guarantee |
| UI producer health age | At most 100 ms | Detect an input/UI hang even if UDP still runs |
| Gyro producer health age | At most 50 ms in gyro mode | Touch mode does not require gyro freshness |

Capture-to-driver time is not touch-to-visible-car-response time. The game may poll less frequently and rendering adds another delay. Measure a visible response separately with high-frame-rate video when feasible. Report p50, p95, p99, worst observed value, sample count, topology, and device state; an average alone hides stalls.

#### 1.4.5 Loss and congestion

Input snapshots stay small and unfragmented on normal LAN paths. Do not request oversized buffers as a cure for loss; they can store stale work. Keep modest socket buffers, inspect drops and queue age, and validate chosen sizes on actual hosts.

A first LAN supervisor observes authenticated feedback, sequence gaps, and RTT trends. As an initial tuning policy, sustained loss above 3% over a one-second window or RTT above twice the stable baseline steps the sender down one rate profile. Recovery requires at least five stable seconds before increasing one step. These thresholds are experimental. Severe age/feedback failures disarm instead of sending faster.

Sequence gaps are diagnostic estimates: reordering, deliberate rate changes, and skipped receiver work can affect interpretation. Keep these counters distinct. Do not claim this simple LAN policy is a general Internet congestion-control implementation. Any future WAN mode requires a separate transport and security design following UDP guidance. [S02]

### 1.5 Input jitter, sensor capture, and battery strategy

#### 1.5.1 Sensor hierarchy

Preferred steering source: Android's game rotation vector, which provides relative orientation without magnetic-north dependence. It can drift, so calibration and drift testing remain necessary. Ordinary rotation vector is a fallback candidate when the preferred source is absent; magnetometer sensitivity must then be tested. Accelerometer-only steering is a visibly labeled reduced-quality fallback, or the app offers touch steering instead. Never silently pretend an accelerometer-only phone has equivalent gyro behavior. [S03]

Do not start by integrating raw gyro values into a homemade orientation system. Do not treat accelerometer X as steering without accounting for gravity and the player's holding angle.

#### 1.5.2 Coordinate system and calibration failures

Calibration records a reference orientation while the user holds the phone comfortably. Compute orientation relative to that reference, remap to the chosen landscape orientation, and extract the intended steering rotation about the calibrated axis. Quaternion sign changes and angular wraparound must not create jumps.

Support landscape-left and landscape-right explicitly. Test devices whose natural display orientation differs. Tilting the phone toward the lap should not unexpectedly become steering. A large orientation discontinuity or screen-orientation change disarms the session and requests recalibration.

Calibration/profile changes happen while disarmed. Never silently auto-center through a sustained corner. Sensitivity and full-lock angle are fixed for the armed session; speed-dependent steering is deferred until trustworthy game telemetry exists.

Reject nonfinite sensor/filter results, malformed orientation values, nonpositive calibration ranges, and impossible timestamp regressions before quantization. A normalization division by zero or invalid quaternion must produce a diagnostic and neutral state, never a saturated steering command.

#### 1.5.3 Rates are requested, not promised

Android delivers sensor callbacks at device-dependent rates. Requested intervals are hints, and certain sensor access is rate-limited on Android 12 and later; exceeding the documented threshold requires an additional permission. Start within 100–200 Hz and avoid requesting the highest possible rate by habit. [S04]

Register the fused sensor on a dedicated callback thread, with zero requested batch latency for driving. Timestamp and copy the needed values immediately; sensor callback arrays must not be retained as though owned by the app. Record observed rate and callback delay. Do not request separate raw gyro and accelerometer streams unless a measured feature needs them.

The producer updates a latest-state record. A separate periodic sender reads it. Repeated transmission of an unchanged, valid held input is intentional; repeated transmission of an unhealthy producer's last value is forbidden.

#### 1.5.4 Filtering without excessive delay

Start with a bypassable, timestamp-aware, first-order low-pass filter on the derived steering angle. A small time constant, initially 8 ms, is an experiment, not a universal setting. Compute smoothing strength using actual elapsed sample time, not an assumed fixed rate.

Tune in this order:

1. Correct coordinate mapping and reference orientation.
2. Correct center and full-lock calibration.
3. Small adjustable center dead zone, initially around 0.5 degrees for testing.
4. Gentle response curve, with a linear option for comparison.
5. Minimum filtering that improves stability without harming correction speed.

Filtering, dead zones, response curves, and game-side sensitivity can compound. Record the game's settings with the app profile. Avoid smoothing pedals merely to make an animation look better; brake input and pedal release should take the shortest valid path. Haptics are optional, sparse, and disabled during baseline sensor measurements.

#### 1.5.5 Multitouch ownership

Android pointer IDs persist through a contact; array indices can change. Each contact acquires one control on initial touchdown and retains that ownership until release/cancel. A second finger must not steal the first finger's role. Handle pointer-down, pointer-up, final-up, cancel, focus loss, and lifecycle transitions independently. [S05]

Protect system-gesture edges, camera cutouts, and navigation areas. A finger sliding outside its visual pad retains ownership within the app's touch stream. A system cancel is a release, not a reason to keep the accelerator held.

#### 1.5.6 Battery and thermal policy

- Run gameplay sensors only while the controller screen is visible and a session needs them.
- In touch-steering mode, disable orientation sampling unless an explicit feature requires it.
- Keep the display awake only during an active session; do not hold a permanent CPU wake lock.
- Do not use busy-spin timing loops, maximum-priority threads, or per-packet logging.
- Keep allocations bounded and reuse network buffers; publish coherent state rather than mutable partially updated fields.
- Lower UI animation before lowering input quality. Offer a clearly indicated lower-rate profile when appropriate.
- Unregister sensors and stop active sending when backgrounded or screen-locked; attempt neutral/disarm first, and rely on the PC watchdog if the notification is lost.
- Measure 30- and 60-minute sessions with battery level, device temperature/thermal state, screen brightness, CPU activity, and latency. Charging and noncharging sessions are separate cases.

Android background sensor restrictions reinforce the foreground-only design. [S04]

### 1.6 PC-side emulation: the principal architectural dependency

#### 1.6.1 XInput is not a device-creation API

An ordinary app cannot create an Xbox-compatible controller merely by calling an XInput polling function or sending Windows keyboard messages. A driver/framework must expose a device that the game accepts. A generic virtual HID joystick is not automatically an XInput controller. Legacy DirectInput mappings may combine Xbox triggers, which can break independent throttle and brake expectations. [S06]

The first product target is a virtual gamepad: steering maps to left-stick X, brake to left trigger, and throttle to right trigger. A virtual gamepad is not a true force-feedback steering wheel. Wheel-class descriptors, force feedback, clutch axes, and wheel-specific game behavior are separate future work.

#### 1.6.2 ViGEmBus is a prototype option, not a maintained default

ViGEmBus and its client libraries are retired/archived. Their own maintainer documents the end of updates and historical updater-domain issues. A newer .NET wrapper cannot make the underlying kernel driver maintained. [S07]

Two explicit tracks:

| Track | Intended use | Decision requirement |
| --- | --- | --- |
| Existing signed ViGEmBus release | Bounded personal prototype on a qualified PC | Verify official package, signature, architecture, current OS loading, trigger behavior, and disconnect/crash behavior; document EOL acceptance |
| Vendor-supported controller framework | Candidate production foundation | Obtain actual SDK access, licensing/redistribution terms, support commitments, signed package, and supported OS/security matrix |

Nefarius VirtualPad is publicly described as a commercial framework for business partners. Public documentation does not establish a free SDK, pricing, entitlement, or drop-in compatibility. Treat it as a vendor-evaluation candidate until access and terms are confirmed. [S08]

If neither route is viable, halt the in-game integration milestone and revise budget/scope. A diagnostics-only input viewer may still support Android testing, but it does not count as a playable controller.

#### 1.6.3 Driver signing and permissions

Virtual kernel drivers face Windows signing requirements. Current Microsoft guidance also documents a Windows Driver Policy affecting older cross-signed packages on in-scope updated systems. Therefore, a successful historical installation is not evidence that the same binary will load on the user's current Windows build. [S09] [S10]

Mandatory policy:

- Obtain drivers only from the verified vendor/project distribution route.
- Check publisher signature, package hash/provenance, architecture, OS build, Secure Boot, Memory Integrity, and relevant Code Integrity logs.
- Keep normal Windows protections enabled during qualification.
- Do not make disabling Secure Boot, Memory Integrity, antivirus, or driver-signature enforcement a normal installation step.
- Elevate for driver installation and narrowly scoped firewall changes only. Gameplay receiver and output host normally run as a standard user if the backend supports that access model.
- Verify licensing for both kernel package and user-mode SDK; record notices and redistribution conditions.
- Do not write a custom kernel driver for the MVP.

Microsoft's Virtual HID Framework can reduce transport-minidriver work, but its documented HID-source path still involves a kernel-mode source driver. It does not provide a turnkey signed Xbox controller backend for a C# app. Building that path introduces WDK, driver testing, signing/certification, crash analysis, and ongoing maintenance. [S11]

#### 1.6.4 Process failure and device lifecycle

A watchdog inside a hung or dead receiver cannot rescue that receiver. Split device ownership into a small **ControllerHost** process with its own watchdog. It receives expiring canonical state from the main receiver through an authenticated-by-OS local IPC channel. It owns the only driver handle and the only report-writing loop.

If the main receiver/UI hangs, ControllerHost expires its lease and submits neutral. If ControllerHost itself dies, the chosen backend must detach or neutralize the virtual device when its client handle closes. Prove that behavior by forced termination. If the backend retains a nonzero report after owner death, it fails this lifecycle gate until a vendor-supported recovery mechanism is established. Do not claim an application watchdog can guarantee recovery from a kernel hang or a frozen PC.

**A suspended output host is a different failure from a terminated output host.** It still holds its driver handle, so handle-close behavior cannot rescue it until something terminates it. The main receiver therefore has an independent host supervisor: it watches report-loop completion progress, not just a generic process heartbeat. Initially, missing progress for 150 ms stops IPC input and triggers termination of the owned child process, followed by the already-qualified driver cleanup. This is a separate recovery target, initially within 250 ms under qualified load; it is not covered by the ordinary 125 ms input-watchdog objective. Test that a blocked SDK submission cannot hide behind another thread's healthy heartbeat. If process termination/cleanup cannot provide bounded recovery on the selected backend, require a vendor-supported driver-level lease or mark that backend unsuitable for the intended safety requirement. Simultaneous whole-PC stalls remain outside user-mode timing guarantees.

### 1.7 Disconnects, reconnects, and firewall friction

#### 1.7.1 Fail-safe output

Neutral means all four stick axes zero, both triggers zero, and all held buttons released. It means releasing the controls; it does not mean stopping the simulated vehicle. Do not automatically apply full brake on signal loss: that is another potentially surprising command.

Any of the following disarms output: data freshness expiry, invalid producer-health flags, app pause/lock, explicit stop, lost control session, receiver/output-host fault, network handover, clock confidence loss, or a driver submission failure.

A single lost snapshot does not disarm. The currently valid state may be held only until its absolute deadline. A later invalid, duplicate, stale, or wrong-session packet must not refresh that deadline.

#### 1.7.2 Recovery must not restore old throttle

After loss, create a new transport session where required, clear all contacts and held buttons, obtain fresh clock confidence, and require neutral inputs plus explicit Resume/Arm. A phone reconnecting while its thumb is still at 80% throttle cannot resume that value automatically.

Use reconnect attempts with jittered delays initially around 0.5, 1, 2, then 5 seconds maximum while the screen remains visible. No drive traffic resumes during those attempts. Network-interface changes invalidate endpoint binding and clock assumptions; recreate sockets and session state.

#### 1.7.3 Firewall and network diagnostics

The receiver needs separate inbound permissions for its TCP control listener and UDP input listener. Windows Firewall can scope traffic by program, protocol, port, address, and profile; explicit block policy can override allow rules. [S12]

Initial rule policy: exact installed executable, exact selected TCP/UDP ports, Private profile only, remote scope LocalSubnet, with explicit installation consent. Enterprise-managed PCs may need an administrator's policy change; the app must explain rather than fight that policy. Public-network support is out of MVP scope. Never ask the user to turn the firewall off.

Manual IP/port entry and a QR containing the same endpoint are the first connection path. Add mDNS discovery later. Discovery must be optional: multicast can fail even when unicast works, and the reverse is also possible.

Diagnostic sequence:

1. Confirm local-network permission on Android and actual Wi-Fi/network selection.
2. Confirm the receiver is bound to the advertised adapter, not loopback, VPN, Docker, or an unrelated virtual interface.
3. Confirm the phone and PC can communicate; the same Wi-Fi name is not proof of reachability.
4. Establish the pinned TLS control connection.
5. Authenticate and exchange session capabilities.
6. Exchange authenticated neutral UDP probes in both directions.
7. Confirm the emulated controller is present and responds in an independent input tester.
8. Check the game binding/profile.

Classify failures distinctly: permission denied, no route, connection refused, TLS pin mismatch, authentication rejected, TCP reachable but UDP silent, wrong session, stale input, driver unavailable, or game binding mismatch. ICMP ping can be an optional hint; its failure is not definitive evidence that app traffic is blocked.

Guest Wi-Fi client isolation, separate VLANs, VPN policies, PC sleep, DHCP changes, multiple NICs, and mobile-data fallback each need an explanatory diagnostic. Do not add router port forwarding or Internet relay to solve an MVP LAN problem.

### 1.8 Android permission changes must be designed in

Declare normal network access and network-state inspection permissions. For direct local sockets while targeting Android 17/API 37 or newer, account for the documented `ACCESS_LOCAL_NETWORK` runtime permission. Android 16 has an opt-in transition path; older device/target combinations behave differently. Gate requests by OS/target conditions and handle denial and later revocation explicitly. Do not lower the target SDK merely to hide the permission requirement. [S13]

Use Android network callbacks to track the chosen local network. Where needed, bind the controller sockets to that network rather than assuming the default Internet-capable route is correct. Avoid globally rebinding every process connection when per-socket binding suffices. [S14]

### 1.9 Additional product traps

- A whole-screen control can still be physically difficult to hold. Fit touch travel to measured thumb reach.
- A narrow home point recreates the original targeting problem. Use the agreed broad neutral band.
- Gyro mode should use both available thumbs: left brake, right throttle.
- Touch mode needs explicit inward-braking hysteresis and neutral rearming; a beautiful color boundary is not a complete gesture state machine.
- A phone offers no physical self-centering wheel or pedal resistance. Haptics and an optional passive tactile guide are hypotheses, not proven substitutes.
- Optional haptic pulses can disturb sensor measurements or comfort; test them separately.
- Games differ in dead zones, steering assistance, trigger thresholds, player slots, and hot-plug handling. Claim compatibility per tested game/profile, not for all PC driving games.
- Anti-cheat or managed-device policies can reject virtual peripherals. Test approved ordinary usage; do not bypass restrictions or inject into games.

## PART 2: Technology Stack & Architecture

### 2.1 Recommended stack and scope

| Area | Selection | Why / constraints |
| --- | --- | --- |
| Android implementation | Kotlin, native Android APIs | Direct sensor, touch, lifecycle, and networking integration; Google's Kotlin-first guidance [S15] |
| Driving surface | Custom Android View and Canvas with direct MotionEvent ownership | Exact multitouch handling, minimal moving parts in the interaction loop |
| Setup/settings | Standard Android/AndroidX UI components | Keep settings separate from the capture hot path; Compose is optional for setup only |
| Android sensors | SensorManager; game rotation vector; dedicated HandlerThread | Fused relative orientation; no homemade fusion in MVP |
| Android UDP | DatagramSocket with reusable byte storage | Sufficient starting point for one phone and small packets; evaluate NIO only if profiling warrants |
| Android TLS control | Platform SSLSocket / TLS implementation | Scoped certificate pinning and framed control messages |
| Android task orchestration | Kotlin coroutines for lifecycle/control work | Not a coroutine launch or heap allocation per sensor sample |
| Android saved settings | AndroidX DataStore | Persist calibrated profiles; never persist an armed state |
| Android trust material | Android Keystore-backed storage as appropriate | Protect device trust tokens; ephemeral traffic keys remain memory-only |
| Windows receiver | C# on supported .NET 10 LTS, latest qualified servicing patch | Native Windows integration and maintainable application logic [S16] |
| Windows setup UI | WPF; core logic independent of UI | Small connection/diagnostic window, not a rendering engine dependency |
| Windows UDP | System.Net.Sockets.Socket | Reusable buffers and explicit receive control |
| Windows control channel | TcpListener/TcpClient and SslStream | Reliable authenticated setup outside the driving data path |
| ControllerHost | Small separate C# process | Sole virtual-device owner; independent expiry enforcement |
| Local IPC | Windows named pipe restricted to current user | No unauthenticated local command endpoint |
| Driver integration | Replaceable backend adapter | Actual vendor SDK/version is chosen only after Phase 1 qualification |
| Message authentication | Platform HMAC-SHA-256; 16-byte truncated tag | Authenticates UDP state; not encryption |
| Randomness and tag comparison | Android SecureRandom / MessageDigest.isEqual; .NET RandomNumberGenerator / CryptographicOperations.FixedTimeEquals | Generate independent keys/tokens with platform cryptography and compare valid-length tags without ordinary string equality |
| Logging | Structured bounded diagnostics; sampled summaries | No blocking log writes per packet |
| Android build | Gradle wrapper, pinned compatible Kotlin/AGP/JDK/SDK toolchain | Exact versions recorded before first build; no floating latest dependencies |
| Cloud build | GitHub Actions Linux Android build and Windows desktop build | User downloads artifacts; no local Android IDE required [S17] |
| Verification | Kotlin/JVM tests, Android instrumentation, .NET tests, physical phone and Windows PC | CI cannot establish radio latency or actual secured-driver compatibility |

**Android baseline proposal:** minimum SDK 26 for the prototype, compile/target SDK 37 for current permission behavior, subject to toolchain qualification. Supporting older Android or additional form factors is a deliberate later decision. Standardize on one tested physical phone before expanding.

**Language exclusions:** Python is useful for offline data analysis but is not the planned production receiver. C++ is reserved for a backend SDK binding or a separately approved driver program if required. Neither a language switch nor a faster language automatically fixes queueing, Wi-Fi delay, or incorrect input semantics.

The core transport and cryptography use platform libraries. Optional QR generation/scanning libraries are selected later after dependency/license review; pairing can begin with an explicit long token and pinned fingerprint. A short numeric code alone is not an adequate replacement for the high-entropy bootstrap token without a separately reviewed password-authenticated protocol.

### 2.2 Logical architecture

```mermaid
flowchart TD
  subgraph Android
    A["Touch ownership and UI health"] --> C["Input engine and safety state"]
    B["Fused orientation and calibration"] --> C
    C --> D["Latest snapshot and paced UDP sender"]
  end
  subgraph Windows
    E["UDP authentication and freshness"] --> F["Expiring latest state over local IPC"]
    F --> G["ControllerHost and watchdog"]
    G --> H["Qualified virtual-controller backend"]
  end
  D --> E
  H --> I["Game controller input"]
  J["Separate pinned TLS control session"] -. "pair, configure, arm, sync" .-> C
  J -. "session and epoch authority" .-> E
```

The network, input engine, and device backend communicate through defined state records. UI widgets do not write the virtual device. Network callbacks do not directly mutate touch ownership. The driver is never fed by multiple competing writers.

### 2.3 Modules and ownership

| Planned module | Owns | Must not own |
| --- | --- | --- |
| Android InputEngine | Normalization, gestures, calibrated steering, current contact state | Socket calls or disk logging in touch callbacks |
| Android SensorSource | Sensor subscription and current oriented sample | UI layout and network cadence |
| Android SessionController | Permissions, trust, arming, epoch, lifecycle | Unbounded sample histories |
| Android Transport | Snapshot encoding, UDP pacing, TLS framing, feedback | Reinterpreting touch gestures |
| Receiver SessionManager | One authorized phone, keys, epochs, capabilities, sync confidence | Driver UI rendering |
| Receiver UDPValidator | Length, authentication, sequence, time and health checks | Publishing rejected states or refreshing leases on invalid data |
| ControllerHost | Device handle, current state, deadline checks, neutralization | Trusting packet arrival alone as source health |
| DriverAdapter | Attach, submit complete report, neutralize, detach, capability/error reporting | Network or app authorization decisions |
| Diagnostics | Stage timestamps, counters, bounded event history | Session keys or bootstrap tokens |

### 2.4 Input model and ergonomic contract

Normalized steering uses -1 for full left, 0 centered, +1 full right. Throttle and brake each use 0–1 independently. Clamp before quantization. No screen coordinates are sent to Windows.

#### Touch-steering mode

- Left thumb acquires steering in a generous stable zone. Relative lateral/arc motion adjusts an absolute steering value.
- On ordinary finger release, an initially 180 ms configurable return-to-center may be tested. Re-touch picks up the currently commanded value without a jump.
- Right thumb starts in a broad neutral band, slides up for throttle, and moves inward for braking.
- Entering braking clears throttle immediately and latches braking mode.
- Leaving the brake lane at a high throttle position produces coast, not restored acceleration.
- Returning anywhere through the neutral band clears the latch; a new upward movement requests throttle.
- Touch-mode throttle and brake are mutually exclusive.

#### Gyro-steering mode

- Calibrated phone rotation controls steering.
- Left thumb starts in its brake pad's neutral band and slides upward for analog braking.
- Right thumb does the same for throttle.
- Both contacts remain independently owned; releasing one does not cancel the other.
- Preserve independent pedal values in the baseline expert mapping. Any optional brake-priority assist must be a clearly named profile with documented release behavior, not an invisible transformation.

#### Safety overrides

Disconnect, cancellation of the whole touch stream, lifecycle stop, producer-health failure, or emergency stop bypasses decorative easing and releases affected outputs. Network fail-safe always neutralizes the complete report. Do not slowly ease a stale accelerator to zero.

### 2.5 Transport endpoints and pairing

Initial configurable defaults:

- UDP input listener: port 49173.
- TCP/TLS control listener: port 49174.
- Phone uses an ephemeral UDP source port; receiver feedback returns to the authenticated, session-bound source endpoint.

These are chosen private-use defaults, not guaranteed exclusive assignments. Detect port collisions and advertise the actual chosen ports. Do not silently switch to another port while retaining an old QR code or firewall rule.

#### First pairing sequence

1. PC user chooses the trusted local adapter and opens a short pairing window.
2. Receiver creates a cryptographically random, single-use 256-bit bootstrap token, initially expiring after 60 seconds.
3. Receiver displays endpoint, protocol version, instance identity, token, and SHA-256 fingerprint of its local TLS certificate in a QR or equivalent verified transfer.
4. Phone checks required permissions, connects to the selected endpoint, and authenticates that exact certificate fingerprint for this connection. A self-signed local certificate is acceptable only under explicit pin verification; never install a trust-all certificate handler.
5. Phone presents the bootstrap token inside the pinned TLS channel. PC requires local confirmation of the pairing request and consumes the token.
6. Receiver negotiates supported protocol version, modes, rate profile, packet sizes, controller capabilities, and source-health thresholds.
7. Receiver creates fresh random session ID and two independent random 256-bit HMAC keys, one per UDP direction, and sends them over the authenticated TLS channel.
8. Both sides perform authenticated neutral UDP probes. A UDP endpoint is bound only after valid session proof, not merely after the first datagram to arrive.
9. Complete clock synchronization and input-neutral checks before explicit arming.

Persistent trusted-device credentials may be introduced after first pairing, protected by OS storage and revocable from the PC. Traffic keys, sequence state, and arm state are always fresh per session. Limit to one active phone/controller in MVP. Reject a second phone; it must not steal the slot silently.

Require TLS 1.2 or newer, prefer TLS 1.3 where both qualified platforms support it, and use platform TLS implementations with maintained cipher policies. Bound unauthenticated control connections, authentication attempts, message sizes, and pairing-window lifetime. Never expose the listeners to the Internet as a convenience fallback. Certificate renewal changes the pin through explicit local re-pairing or an authenticated identity-rotation procedure; a pin mismatch cannot silently become a successful connection.

**Security scope:** TLS protects setup/configuration confidentiality. HMAC authenticates driving packets and prevents undetected modification/replay under the sequence/session rules. The proposed UDP payload is not encrypted, so LAN observers can read its values. If payload confidentiality is required, adopt a vetted DTLS or other reviewed authenticated-encryption transport in a new protocol revision; do not improvise an encryption scheme.

### 2.6 Exact input datagram: DRC protocol version 1

**Fixed length: 88 bytes.** All multi-byte integers are little-endian. Signed fields use two's complement. Encoding is explicit; never copy a native C#/Kotlin memory structure because padding and layout are not the protocol.

| Offset | Bytes | Field | Wire type | Meaning |
| --- | --- | --- | --- | --- |
| 0 | 4 | magic | Four bytes | ASCII DRC1: hexadecimal 44 52 43 31 |
| 4 | 1 | protocol_version | Unsigned 8-bit | Exactly 1 |
| 5 | 1 | message_type | Unsigned 8-bit | 1 = INPUT_STATE |
| 6 | 2 | flags | Unsigned 16-bit | Defined below |
| 8 | 8 | session_id | Unsigned 64-bit | Random, nonzero current-session identifier; not an authentication secret |
| 16 | 8 | sequence | Unsigned 64-bit | Starts at 1; strictly increases for every input datagram |
| 24 | 8 | sender_tx_us | Unsigned 64-bit | Android monotonic microseconds at packet construction immediately before send |
| 32 | 8 | steering_sample_us | Unsigned 64-bit | Same clock domain; sensor event time for gyro, capture time for touch steering |
| 40 | 4 | control_epoch | Unsigned 32-bit | PC-authorized generation for current arm/profile state |
| 44 | 4 | buttons | Unsigned 32-bit | Complete held-button bitmask |
| 48 | 2 | left_x | Signed 16-bit | -32767…32767; steering in driving profiles |
| 50 | 2 | left_y | Signed 16-bit | Reserved/general axis; zero in MVP driving profile |
| 52 | 2 | right_x | Signed 16-bit | Reserved/general axis; zero in MVP driving profile |
| 54 | 2 | right_y | Signed 16-bit | Reserved/general axis; zero in MVP driving profile |
| 56 | 2 | left_trigger | Unsigned 16-bit | 0…65535; brake |
| 58 | 2 | right_trigger | Unsigned 16-bit | 0…65535; throttle |
| 60 | 4 | sensor_age_us | Unsigned 32-bit | Age of latest fused orientation at send; zero if unused |
| 64 | 4 | ui_health_age_us | Unsigned 32-bit | Time since healthy UI/input-loop heartbeat, not since the last finger movement |
| 68 | 4 | reserved | Unsigned 32-bit | Must be zero in version 1 |
| 72 | 16 | authentication_tag | 16 raw bytes | First 16 bytes of HMAC-SHA-256 over bytes 0–71, using the phone-to-PC session key |

Total authenticated content is 72 bytes plus a 16-byte tag. A datagram of any other size is not INPUT_STATE v1 and must not be partially parsed as one.

#### Flags

| Mask | Name | Meaning |
| --- | --- | --- |
| 0x0001 | ARMED | Sender believes current epoch is armed; PC authority still decides |
| 0x0002 | UI_HEALTHY | Current touch ownership/lifecycle and UI heartbeat are valid |
| 0x0004 | SENSOR_HEALTHY | Current orientation source is valid; required only in gyro mode |
| 0x0008 | GYRO_MODE | Current authorized mode is gyro steering |
| 0x0010 | STOP_REQUESTED | Authenticated request to neutralize/disarm immediately |
| Other bits | Reserved | Must be zero; reject unsupported flags in v1 |

Unarmed probes contain neutral axes, zero triggers/buttons, and ARMED clear. They establish transport health but do not authorize gameplay. If STOP_REQUESTED is set in an otherwise validated current-session/current-epoch message, clear output and disarm; do not require its axis fields to describe a brake maneuver.

#### Axis quantization and backend conversion

Steering is normalized -1…1, multiplied by 32767, rounded, then clamped. Version 1 rejects -32768 to maintain symmetric wire endpoints. Trigger values use 0…65535 for transport; an Xbox-compatible backend converts them to 0…255 by scaled rounding. The wire precision does not magically increase the final device's trigger resolution.

XInput's documented stick representation is signed 16-bit and its triggers are 8-bit. Mapping to a generic HID backend may differ and must be explicit in that adapter. [S18]

#### Button allocation

| Bit | Logical button |
| --- | --- |
| 0–3 | D-pad up, down, left, right |
| 4–7 | A, B, X, Y |
| 8–9 | Left bumper, right bumper |
| 10–11 | Back, Start |
| 12–13 | Left-stick press, right-stick press |
| 14–31 | Reserved; zero in v1 |

Map logical bits to backend button constants explicitly; this bit layout is not the native XInput mask. Validate contradictory D-pad states according to the selected profile; the first driving UI need not expose these buttons.

Held-state repetition repairs a lost release on the next received snapshot; the watchdog covers total loss. It does not guarantee a very short tap is seen if both its press and release are lost. Gear-shift pulses and other discrete actions require a future separately specified deduplicated event channel with event IDs, expiry, and acknowledgment. Do not build a retransmission loop for old entire controller states to solve that problem. Disable unsupported discrete controls in MVP rather than imply reliable delivery.

### 2.7 Exact receiver feedback datagram

**Fixed length: 80 bytes.** Same integer byte order. Sent at most 20 times per second during an authenticated session.

| Offset | Bytes | Field | Meaning |
| --- | --- | --- | --- |
| 0 | 4 | magic | Same DRC1 bytes |
| 4 | 1 | protocol_version | 1 |
| 5 | 1 | message_type | 2 = STATUS |
| 6 | 2 | status_flags | 0x0001 armed; 0x0002 driver ready; 0x0004 stale/disarmed fault; 0x0008 sync valid; remaining bits zero |
| 8 | 8 | session_id | Current session |
| 16 | 8 | feedback_sequence | Independent, increasing PC-to-phone sequence |
| 24 | 8 | echoed_input_sequence | Most recent admissible INPUT_STATE represented by this feedback |
| 32 | 8 | echoed_sender_tx_us | That INPUT_STATE's original Android send timestamp |
| 40 | 8 | pc_receive_us | PC monotonic receive time of that input |
| 48 | 8 | pc_send_us | PC monotonic time constructing this feedback |
| 56 | 8 | last_applied_sequence | Last input sequence whose report submission completed successfully; zero if none in this session |
| 64 | 16 | authentication_tag | HMAC-SHA-256 truncated to 16 bytes over bytes 0–63, using the PC-to-phone key |

Feedback reports backend submission, not proof that a game rendered the input. It is not permission to replay an old input and it is not an acknowledgment that the sender must wait for.

RTT from an echoed sample subtracts PC residence time: phone receive time minus echoed phone send time, minus PC send time minus PC receive time. Only combine differences within each device's clock domain. Reject impossible negative intervals and samples with known scheduling anomalies. Do not directly subtract unrelated Android and Windows clock readings.

### 2.8 Bandwidth budget

At 125 Hz, 88-byte input packets carry 11,000 application bytes per second, or 88 kilobits/s. With ordinary IPv4 and UDP headers, that direction is approximately 14,500 bytes/s or 116 kilobits/s. IPv6 headers make it approximately 17,000 bytes/s or 136 kilobits/s, excluding extension headers.

At 20 Hz, 80-byte feedback packets add 1,600 application bytes/s; with IPv4/UDP headers, approximately 2,160 bytes/s. Combined IPv4 traffic is approximately 16,660 bytes/s or 133.28 kilobits/s before TLS control traffic and link-layer overhead.

Wi-Fi airtime includes additional framing, acknowledgments, contention, and retries. Small bandwidth does not mean negligible airtime or guaranteed low latency. No screen streaming, video, audio, or analytics upload shares the MVP driving loop.

### 2.9 TLS control framing and command semantics

Use a four-byte unsigned big-endian byte-length prefix followed by that many UTF-8 JSON bytes inside TLS. This control-channel framing deliberately differs from the fixed little-endian UDP layout. Maximum control message body: 4,096 bytes. Reject invalid UTF-8, oversized lengths, unknown mandatory fields, unsupported protocol versions, and malformed messages; avoid allocating directly from an untrusted claimed length.

Every control command carries protocol version, unique request ID, current session ID where applicable, command type, and validated body. Commands include Pair, OpenSession, Capabilities, Sync, Configure, Arm, Disarm, Heartbeat, and CloseSession. Responses correlate by request ID. Repeated Arm/Configure/Disarm commands are idempotent; they do not create duplicate virtual devices or toggle state.

The receiver owns `control_epoch`. Increment it on disarm, rearm, mode/profile changes, or calibration changes. UDP packets cannot authorize a new epoch by arriving with a larger number. If the epoch would wrap, create a fresh session. Keys/session also change after a full reconnect or receiver restart.

No firmware-like action, game command, settings change, or pairing secret is embedded in the high-rate INPUT_STATE body.

### 2.10 Clock domains and stale-packet rejection

Android uses elapsed-realtime monotonic time converted to microseconds. SensorEvent timestamps share the documented elapsed-realtime time base. Touch event time is commonly in an uptime-related domain; do not assume it is directly subtractable from elapsed realtime across sleep. Record touch-handler capture time with the chosen canonical clock, and keep event timestamps as separately converted diagnostics when needed. [S19] [S20]

Windows uses a monotonic performance counter converted with its actual frequency. ControllerHost and receiver agree on the same PC time base; wall clocks, time zones, NTP corrections, and daylight-saving changes are irrelevant to leases.

Before arming, exchange at least eight short four-timestamp synchronization samples over the control channel. Let P1 be PC send, A2 Android receive, A3 Android reply, P4 PC receive, all in microseconds. Estimate PC-minus-Android offset as the average of P1−A2 and P4−A3. Estimated network RTT is (P4−P1)−(A3−A2).

Choose a low-RTT valid sample set and maintain an uncertainty bound including half the RTT, endpoint timestamping uncertainty, and clock drift since synchronization. Half RTT does not establish symmetric paths or exact one-way latency. Repeat synchronization approximately every five seconds and after any relevant discontinuity. Qualify the drift allowance on actual hardware; do not assume an unmeasured oscillator specification.

Map Android sender time into PC time using the current offset. Compute estimated packet age and its conservative upper bound. Only admit a driving packet if that upper bound is within 40 ms and clock uncertainty is within 10 ms. Reject implausible future timestamps beyond the uncertainty allowance. If confidence is insufficient, remain neutral and show a diagnostic rather than silently treating age as zero.

For a newly admissible packet, its output deadline is the earlier of:

- Its PC receive time plus 100 ms.
- Its mapped sender time minus offset uncertainty plus 100 ms.

This prevents a delayed packet from gaining a fresh full lease just because it arrived now. ControllerHost rechecks this absolute deadline when submitting a report. Queued IPC cannot renew it.

Source ages are additional independent checks. A new send timestamp is not proof that sensor/UI state is new. Saturate transmitted age counters on overflow; never wrap them into an apparently fresh small number.

### 2.11 Packet-admission order

1. Bound datagram size before detailed parsing; reject truncated/oversized packets.
2. Check magic, version, type, reserved fields, and a bounded lookup for the session.
3. Check permitted endpoint and per-session/per-source receive rate limits.
4. Verify HMAC in constant time using the correct directional key.
5. Verify current control epoch, negotiated mode, flags, numeric ranges, and bit masks.
6. Verify sequence is strictly newer than the accepted high-water mark; no sequence wrap is permitted within a session.
7. Validate monotonic timestamps, packet age, producer-health flags/ages, and current receiver arming authority.
8. Handle authenticated stop/disarm semantics; otherwise publish the complete state and its absolute deadline atomically.
9. Advance accepted state/sequence metadata only under the defined admission policy. Rejected traffic never renews a driving lease.

Apply a configurable gross flood cap before expensive work and an authenticated cap initially at 250 input packets/s for this 125 Hz profile. No response is sent to arbitrary unauthenticated UDP traffic, preventing amplification. Do not permit endpoint migration through UDP alone; renegotiate it over the authenticated control session.

### 2.12 Arming, disarming, and lifecycle state machine

```mermaid
stateDiagram-v2
  [*] --> Disconnected
  Disconnected --> PairedNeutral: Authenticated control and UDP probes
  PairedNeutral --> Armed: Sync valid, neutral stable, explicit Arm
  Armed --> FaultNeutral: Timeout, lifecycle loss, stop, or backend fault
  Armed --> PairedNeutral: Intentional disarm
  FaultNeutral --> PairedNeutral: Fault resolved and inputs cleared
  PairedNeutral --> Disconnected: Session closed
  FaultNeutral --> Disconnected: Link or process lost
```

Initial arming requires at least 500 ms of neutral controls, healthy sources, valid timing, and the player's explicit action. A normal held gyro orientation is not neutral if calibration maps it to a turn; the player must center it. Reconnecting never transitions directly to Armed.

Define the arming-neutral tolerances explicitly: all buttons released, both triggers at zero after their configured release dead zones, and steering within an initially proposed 2% normalized center window for the full interval. Tune and version these tolerances with the profile. A UI/input-loop heartbeat is posted on the main input thread at a regular visible-session cadence, initially the display callback up to 60 Hz; absence of touch movement is not a fault. A working network thread cannot manufacture this heartbeat on behalf of a blocked input thread.

Input state and arming authority are distinct. The Android ARMED flag is a claim; the PC's session/epoch/state is authoritative. TLS EOF disarms immediately when detected; a half-open TLS connection is also covered by explicit control heartbeats initially every second and a three-second control timeout. UDP freshness remains the faster safety mechanism.

Phone feedback silence triggers a warning after approximately 250 ms and local stop/disarm after 500 ms; these are reverse-path diagnostics, not replacements for the PC's 100 ms input lease. Send neutral/Disarm opportunistically on normal exit, but never depend on an exit packet arriving.

### 2.13 Windows output-host contract

Named-pipe access is restricted to the expected current user; reject an unexpected client identity. Bind an IPC session to the current controller session/epoch, enforce monotonically increasing input sequence, and validate deadlines/ranges again. Keep the IPC mailbox capacity one. UI telemetry is a separate low-frequency stream and cannot block device output.

ControllerHost performs these tasks on its own report loop:

1. Read the newest admissible canonical state.
2. Check session, epoch, source validity, and deadline at submission time.
3. Submit a complete report through the selected adapter.
4. If no current valid authority/state exists, submit neutral and latch the fault.
5. On a backend error, stop claiming input was applied, disarm, and expose the error to the receiver.

Normal shutdown sends neutral before disposing the virtual device. Qualification must separately test main-app crash, output-host crash, process suspension, device-handle loss, PC sleep/resume, and reboot. Do not increase thread priority to real-time as a workaround for an unhealthy process.

ControllerHost publishes a bounded, low-rate health record containing its report-loop progress counter, last successful report-submission time, backend status, and last applied input sequence. The receiver's independent supervisor uses that progress to detect an output-worker hang and executes the owner-termination/cleanup policy from Part 1.6.4. This supervisory path must not use the same blocked IPC write or UI dispatcher it is intended to monitor. After termination, start a new host only in neutral/disarmed state; never restore the terminated host's last report.

### 2.14 Build and distribution without local Android Studio

The future source repository will include the Android project, receiver/output-host projects, protocol specification/test vectors, test suites, dependency lock information, and build workflows. No implementation files are created as part of this blueprint.

Cloud build plan:

1. Pin a compatible Android toolchain and .NET SDK; record the full version set.
2. Build Android with the Gradle wrapper on a hosted Linux runner.
3. Build the receiver/output host on a hosted Windows runner.
4. Run pure protocol/state-machine tests on every change; use Android emulator tests where useful.
5. Publish a test APK, Windows application package, hashes, version/protocol metadata, and concise installation notes as build artifacts.
6. Protect signing credentials as repository/environment secrets; do not place them in source or untrusted pull-request builds.
7. Keep the prototype APK signing identity stable across builds so reinstalling an update does not unexpectedly fail with a different signer. A public-release signing process is a later, separate milestone.
8. Pin third-party workflow actions by reviewed immutable references and record dependency provenance.

GitHub-hosted build capacity, private-repository quotas, artifact retention, and signing services have account-specific limits/costs that must be checked before use. Cloud compilation does not install a kernel driver on the user's PC, certify that driver, or test a physical phone's gyro/radio behavior. [S17] [S21]

## PART 3: Phased Step-by-Step Implementation Plan

### 3.1 Rules for executing the plan

Each phase has a concrete deliverable, observable test, and stop condition. Complete the earliest failing layer before debugging later layers. A change that bypasses authentication or expiry for convenience is not a successful milestone.

Owner labels: **Developer** prepares implementation/build/test artifacts later; **Tester** operates the real phone/PC and reports observations. One person can hold both roles. The user does not need to learn an Android IDE to be the tester.

Before coding, fill a one-page compatibility card with phone model/Android version/sensor availability; PC OS build/CPU architecture/security settings; first game/version/storefront; router/topology; and available GitHub access. These facts are currently open. The blueprint can proceed as a plan, but a compatibility claim cannot.

### Phase 1: PC Server & Virtual Driver Setup — The Foundation

**Goal:** prove that a standard-user Windows application can control one accepted virtual gamepad in the selected game and that failures release it correctly.

#### Step 1.1 — Capture the actual environment

1. Tester records Windows edition/build/architecture, security settings, existing controller software, and first target game.
2. Developer checks candidate backend support and license/redistribution terms against that exact environment.
3. Record whether this is the bounded ViGEmBus prototype track or a vendor-supported framework evaluation.
4. Mark all unsupported assumptions explicitly. Do not uninstall existing unrelated drivers to obtain a clean-looking test result.

**Deliverable:** compatibility card and backend decision record.

#### Step 1.2 — Qualify the driver package

1. Obtain the official package and SDK using the vendor's current distribution route.
2. Record package version, signature, hash, download provenance, license, and architecture.
3. Install with elevation if required; reboot only if the installer requires it.
4. Confirm the virtual bus/device is healthy and Code Integrity has not blocked it.
5. Keep Secure Boot and Memory Integrity enabled. If the candidate cannot load under the intended baseline, stop and reassess the backend.

**Stop condition:** the driver requires disabling normal security protections or has no usable/supportable acquisition path. Do not proceed to Android networking as though the foundation passed.

#### Step 1.3 — Build the local-only controller exerciser

This will be the first implementation milestone after blueprint approval. It has no phone dependency and initially no network listener.

Build the receiver/output-host test package on the planned Windows cloud runner and publish a self-contained x64 .NET application package where practical. The tester downloads/runs it; local Visual Studio or a .NET development SDK is not required merely to operate that package. Application signing, driver signing, and APK signing are three separate distribution concerns. Record the actual publisher/signing status of prototype desktop artifacts rather than claiming that a signed vendor driver makes the application's executable signed.

1. Create one virtual device through DriverAdapter in ControllerHost.
2. Submit neutral and confirm it with an independent input API tester.
3. Sweep steering through center, left, and right.
4. Sweep each trigger separately through 0, 25, 50, 75, and 100%.
5. Test both triggers simultaneously to expose merged-axis behavior.
6. Test representative held-button press/release and ensure no toggle semantics slipped in.
7. Use the game's controller settings to bind/observe input; then perform a low-speed driving check.

Windows' legacy controller panel may not be sufficient to prove independent Xbox trigger values. Use an XInput-aware tester where that is the target path. [S06] [S18]

**Deliverable:** repeatable local analog-control evidence and a recorded game binding/profile.

#### Step 1.4 — Add independent watchdog and lifecycle tests

1. Feed expiring synthetic reports from main receiver to ControllerHost through restricted local IPC.
2. Stop updates at full throttle and verify the 100 ms lease/125 ms test objective.
3. Suspend and terminate the main process separately.
4. Terminate ControllerHost separately and verify the backend's handle-close/device-detach behavior.
5. Suspend ControllerHost and deliberately stall its report worker; verify the independent supervisor terminates the owned process and the backend clears/detaches within the separate 250 ms test target. Failure to recover requires a different backend/driver-level lease, not a longer invisible hold.
6. Repeat at full steering, full brake, and held button.
7. Repeat after PC sleep/resume and with game focus changes.
8. Verify normal operation under a standard user; privilege is needed only for approved setup actions.

If killing ControllerHost leaves the game permanently reading nonzero input, this step fails even if normal shutdown works.

#### Step 1.5 — Prepare connection diagnostics and installation boundary

1. Reserve/check selected UDP/TCP ports and chosen local adapter.
2. Prepare explicit, narrow Private-profile firewall setup with reversible uninstall behavior.
3. Provide diagnostics for port conflicts, backend absence, and permissions.
4. Keep signing/installer work separate from core receiver logic.

#### Phase 1 exit gate

- [ ] Qualified backend loads on the actual secured Windows baseline.
- [ ] Independent trigger and steering values are verified outside and inside the first game.
- [ ] One device has one report writer; repeated launch does not create ghost devices.
- [ ] Main-app hang/crash cannot leave live input past the tested watchdog bound.
- [ ] Output-host death produces qualified device removal/neutral behavior.
- [ ] Output-host suspension/report-worker stall triggers independently supervised recovery within its separate qualified target.
- [ ] Driver errors are surfaced and disarm output.
- [ ] Standard-user operation and approved setup elevation are documented.

**Estimated effort:** several focused development days for a working SDK path; driver access, licensing, or policy incompatibility can block the schedule indefinitely. Custom driver development is a separate project, not a quick addition to this estimate.

### Phase 2: Android Client UI & Input Capture

**Goal:** a real installable landscape Android controller with correct gestures, real sensors, and measured producer health, initially testable without the PC network.

#### Step 2.1 — Establish a repeatable cloud build

1. Developer creates the native Kotlin project and pinned toolchain configuration later.
2. Configure a stable prototype signing identity and protected build credentials.
3. Add an Android cloud build that produces the APK and test results.
4. Tester downloads and installs the APK using the phone's permitted installation flow.
5. Confirm that updating the APK preserves the intended app identity and saved profiles.

**Deliverable:** repeatable install/update process without local Android Studio. Emulator-only success is not sufficient.

#### Step 2.2 — Implement the landscape interaction surface

1. Provide touch-steering and gyro/two-pedal modes from the agreed sketches.
2. Implement both landscape orientations, cutout/navigation insets, and thumb-safe margins.
3. Fit control travel to a short grip-calibration exercise; persist normalized geometry rather than raw pixels alone.
4. Implement broad neutral bands and visible input percentages for diagnostics.
5. Keep mode changes and geometry editing disabled while armed.
6. Make active regions generous and preserve contact ownership when fingers slide across visual boundaries.

**Deliverable:** locally responsive touch control with normalized values, not merely animated graphics.

#### Step 2.3 — Implement contact ownership and gestures

1. Track pointer IDs, not pointer array positions.
2. Define left/right ownership on initial touchdown and reject conflicting acquisition.
3. Implement the touch-mode pedal states: neutral, throttle, brake-latched, coast-awaiting-neutral.
4. Require neutral traversal and a new upward movement before throttle returns after braking.
5. Implement independent gyro-mode left/right pedal values.
6. Handle every release/cancel/lifecycle route and clear stuck contacts.
7. Keep the optional steering release easing separate from the immediate safety release path.

**Tests:** both finger-down orders; both lift orders; a third accidental contact; dragging outside regions; rapid re-touch; system navigation; notification interruption; screen lock; app switch; display rotation; and UI cancellation while both pedals are active.

#### Step 2.4 — Integrate actual gyro steering

1. Enumerate device sensors and report availability accurately.
2. Subscribe to game rotation vector at requested 100 Hz on a dedicated callback thread.
3. Record sensor event and callback times; measure actual cadence and callback age.
4. Calibrate reference orientation at rest in the user's comfortable grip.
5. Implement relative orientation, landscape remapping, full-lock angle, inversion, and timestamp-aware filtering.
6. Compare filter bypass versus the initial filter and tune against correction speed.
7. Disable or label unsupported fallback modes; never silently reuse stale gyro data.

Start angle comparisons around 20, 25, and 35 degrees each way, but let the comfortable grip and correction test determine the profile. These are test candidates, not a universal full-lock recommendation.

#### Step 2.5 — Add producer-health and lifecycle control

1. Update a healthy UI/input-loop heartbeat while the driving surface is active, even if a finger is stationary.
2. Track the last genuinely new sensor event separately from network sends.
3. Mark sources unhealthy after their thresholds; clear drive output and request disarm.
4. Stop gameplay sampling in background and disable unused sensors in touch mode.
5. Store calibration/settings, but never restore contacts, pedal positions, or arming from persistence.

#### Phase 2 exit gate

- [ ] Actual phone installs/updates from cloud-built APKs.
- [ ] Both landscape orientations have usable, unclipped controls.
- [ ] Independent fingers never exchange roles.
- [ ] Brake exit cannot restore old throttle.
- [ ] Gyro follows the intended axis across comfortable holding positions.
- [ ] Held contact remains valid without continual movement.
- [ ] Frozen UI and frozen sensor streams are detected independently.
- [ ] Pause, cancel, lock, and background transitions clear active input.

**Estimated effort:** approximately one to two focused weeks including physical-device feedback; difficult device-specific behavior can extend it. Do not quote a delivery date before the hardware card and Phase 1 gate are resolved.

### Phase 3: The Networking Layer — UDP Socket Implementation

**Goal:** authenticated, fresh, correctly mapped state reaches the already-qualified PC output path, with predictable overload/disconnect behavior.

#### Step 3.1 — Freeze protocol contracts before integrating

1. Review the 88-byte input layout, 80-byte feedback layout, byte order, flags, normalized ranges, button mapping, and control framing.
2. Define fixed example test vectors and expected decode results in both languages.
3. Test signed axis endpoints, zero, trigger endpoints, reserved-bit rejection, truncated datagrams, wrong lengths, and tag mismatch.
4. Ensure packet encoding is independent of host memory layout.
5. Keep protocol version mismatch explicit; never guess a layout from packet length alone.

**Deliverable:** one versioned interoperability contract and cross-language vectors. No driver device is fed by a parser until malformed-message tests pass.

#### Step 3.2 — Establish permission-aware local connectivity

1. Check OS/target-specific Android LAN permission requirements before socket creation.
2. Offer explicit local network/receiver endpoint selection; bind the actual network as needed.
3. Establish the pinned TLS control connection and bootstrap pairing.
4. Negotiate the mode, profile, rates, backend capabilities, and session limits.
5. Transfer fresh session identity/keys through TLS.
6. Confirm authenticated neutral UDP probes and correct return routing.
7. Keep driving disarmed during all diagnostics.

**Deliverable:** distinguishable control-connected and UDP-healthy states. A green TCP connection alone is not enough to display Ready to drive.

#### Step 3.3 — Implement paced sender and bounded receiver

1. Sender periodically reads the latest coherent input snapshot and health flags.
2. Encode one full INPUT_STATE with a new sequence, current send time, ages, epoch, and tag.
3. Skip missed deadlines rather than catching up old samples.
4. Receiver runs the full admission order and publishes at most one newest state.
5. Transfer that canonical state and its absolute deadline to ControllerHost.
6. ControllerHost performs final validation and submits a complete backend report.
7. Feed diagnostic STATUS packets back without waiting for them before the next input.
8. Verify actual loop rates and allocations; tune only after measurement.

#### Step 3.4 — Add clock confidence and explicit arm authority

1. Perform the initial synchronization exchanges and bound uncertainty.
2. Confirm fresh, healthy neutral inputs for 500 ms.
3. Require explicit Arm and negotiate the authorized epoch.
4. Reject old epochs, stale but increasing packets, future timestamps, and invalid producer health.
5. On disarm, clear state and invalidate the epoch before awaiting Android acknowledgment.
6. Test that delayed pre-disarm packets cannot reactivate the controller.

#### Step 3.5 — Prove loss/recovery behavior

1. Drop isolated packets and check that the next complete snapshot repairs state.
2. Drop a release packet and confirm the next neutral snapshot repairs it.
3. Stop all UDP traffic at full input and verify PC neutralization.
4. Freeze the Android UI while networking continues; verify producer-health rejection.
5. Freeze the gyro producer while UI/networking continue; verify gyro invalidation.
6. Simulate reverse-path loss, control-channel loss, Wi-Fi handover, phone app restart, receiver restart, and PC sleep.
7. Confirm reconnect always returns to neutral/disarmed and requires explicit Resume.

#### Step 3.6 — Harden the receiver's network boundary

1. Reject bad authentication without generating amplifying replies.
2. Apply packet-size, rate, queue, and processing-time caps.
3. Verify a second phone cannot take control.
4. Verify changing the UDP source endpoint without authenticated renegotiation fails safely.
5. Keep secrets out of logs and crash reports.
6. Test updated executable paths and firewall rules during app upgrades.

#### Phase 3 exit gate

- [ ] Actual phone controls the selected game through authenticated UDP.
- [ ] Packet layout and numeric mapping match in Kotlin and C#.
- [ ] Bad/old/reordered/stale traffic cannot overwrite fresh state or renew its lease.
- [ ] Independent UI/sensor freshness checks survive a still-running sender.
- [ ] Main receiver stalls are contained by ControllerHost expiry.
- [ ] Network handover and reconnect never restore nonzero inputs automatically.
- [ ] No unbounded queue, per-callback sender, or state retransmission backlog exists.
- [ ] Permission/firewall/driver failures have distinct actionable diagnostics.

**Estimated effort:** roughly one to two focused weeks after both prior gates pass. Authentication, clock uncertainty, and crash behavior are included in the milestone, not deferred as optional polish.

### Phase 4: Syncing, Calibration, and Stress Testing

**Goal:** establish quantified latency, reliable recovery, and a control layout that outperforms the user's baseline on the selected hardware/game.

#### Step 4.1 — Instrument the complete path

Record sampled stage timestamps: source event, callback receipt, normalized-state publication, packet construction/send, PC receive, admission completion, IPC publication/receipt, driver submit start/completion, and last-applied feedback. Keep clock-domain conversion and uncertainty alongside every cross-device measurement.

Record counters: source rate, missed send deadlines, packet gaps, reordered/duplicate/stale/auth-failed packets, watchdog activations, UI/sensor stalls, queue age, driver errors, reconnect count, and current rate profile. Write bounded summaries off the hot path. A raw Wireshark capture helps network diagnosis but cannot by itself establish sensor-to-game latency.

#### Step 4.2 — Establish reproducible baselines

1. Fix phone brightness, charging state, full-lock angle, filter settings, and game controller settings.
2. Record PC load, frame-rate cap, adapter, radio band, router distance, and topology.
3. Test baseline Ethernet-PC/Wi-Fi-phone, then both devices on Wi-Fi.
4. Test 100 Hz versus 200 Hz sensors and 60/90/125 Hz sends one variable at a time.
5. Compare filter bypass to the candidate filter with the same maneuver.
6. Report latency distributions with sample counts and the actual freshness rejection rate.

Do not improve a latency number merely by rejecting most hard cases without reporting those disarms. Responsiveness and availability are separate metrics.

#### Step 4.3 — Exercise the failure matrix

| Test | Initial stimulus | Pass behavior |
| --- | --- | --- |
| Packet loss | 1%, 3%, 5%, then 10% controlled random loss | No stuck held input; report loss/disarms honestly |
| Burst loss | 50, 100, 250, and 1,000 ms gaps | Lease expires as specified; no automatic rearm |
| Delay/jitter | Add 10–100 ms variable delay | Old state is rejected; no historical replay |
| Reordering/duplication | Deliver older sequence after newer | Newest accepted state remains authoritative |
| Wrong protocol | Bad magic/version/type/length/reserved bits | Reject without crash or output mutation |
| Replay | Old sequence, old session, old epoch | Reject, no lease renewal |
| Source producer stall | Freeze UI or gyro only | Disarm despite a live sender/socket |
| Receiver stall | Suspend main receiver | ControllerHost neutralizes independently |
| Output owner death | Kill ControllerHost at full throttle | Qualified backend detaches/neutralizes; otherwise gate fails |
| Output owner hang | Suspend ControllerHost or stall report completion | Independent supervisor terminates it; driver cleanup/lease recovery meets its separate target |
| Phone lifecycle | Home, lock, call/interruption, rotation | Contacts clear and drive state disarms |
| PC lifecycle | Sleep, wake, adapter change, reboot | Neutral/disconnected; fresh session on recovery |
| Firewall | TCP only, UDP only, profile mismatch | Correct diagnostic, no suggestion to disable protection |
| Router isolation | Guest network/client isolation | Clear reachability failure; manual IP does not falsely claim success |
| Multiple interfaces | VPN, virtual NICs, Ethernet plus Wi-Fi | Correct advertised/bound endpoint; no silent route drift |
| Permission lifecycle | Deny/revoke Android LAN permission | Neutral, explanatory recovery path |
| CPU/GC/disk load | Build/download/log pressure during play | Bounded queue age; expiry still observable |
| Thermal session | 30 and 60 minutes, charging/noncharging | No hidden rate collapse; report heat, power and latency |
| Saturation | Concurrent household downloads/uploads | Rate adaptation or explicit safe disarm, never backlog replay |
| Virtual-device conflict | Physical gamepad, Steam Input, other mapper | Document profile; no unintended double input |

Impairment tooling must operate only on the test flow/network. Record actual observed impairment rather than assuming a configured percentage equals delivered conditions. Do not weaken system security to perform these tests.

#### Step 4.4 — Validate the ergonomic hypothesis

Compare, on the same car and track:

1. User's current Monect setup with its own tuned settings.
2. Gyro steering plus independent left/right analog pedal pads.
3. Touch steering plus inward braking and broad neutral band.

Give each layout a familiarization period. Counterbalance test order across sessions to reduce simple learning/fatigue bias. Include gentle straight-line corrections, a repeated corner, sudden full-throttle-to-brake transitions, trail braking where appropriate, and deliberate thumb lift/replacement. Add haptics and the optional passive guide only as separate variants after the software baseline.

Measure missed braking actions, accidental throttle/brake activations, steering corrections/oscillation, glances at the phone, completion consistency, and reported hand discomfort after a sustained session. Use a direct familiarization/debrief rather than inferring comfort from lap time alone.

Initial user-study decision target: fewer missed/accidental actions and fewer glances than the user's Monect baseline, without worse correction control or increased discomfort. Set numerical improvement thresholds after collecting the baseline, not by inventing an unsupported resale/product-success score. Early testing with one user is formative evidence; broader product claims require broader testing.

#### Step 4.5 — Freeze the first qualified profile and release candidate

1. Select the first game, hardware combination, mode, full-lock angle, curve, filter, sensor/send rates, and driver backend.
2. Document known unsupported modes/devices and the precise permission/installation steps.
3. Repeat the critical disconnect/crash/stale-input tests after final tuning.
4. Run a clean-machine installation test with the intended security baseline.
5. Generate versioned artifacts, checksums, dependency/license inventory, protocol version, and rollback instructions.
6. Separate experimental profiles from the qualified default.

#### Phase 4 exit gate

- [ ] Full-path p50/p95/p99/worst timing is recorded with uncertainty and sample counts.
- [ ] Controlled baseline meets agreed targets or deviations are explicitly accepted/re-scoped.
- [ ] Every critical stale-input/disconnect/crash test has repeatable evidence.
- [ ] Both independent triggers work through the chosen backend and game bindings.
- [ ] Android permission behavior is qualified across the supported OS/target combinations.
- [ ] Sustained-session heat/power behavior is acceptable on the first supported phone.
- [ ] At least one layout improves the user's measured control experience sufficiently to justify continuation.
- [ ] Clean installation, update, uninstall, and rollback are documented.

**Estimated effort:** one to two focused weeks of iteration once real hardware and a target game are continuously available. Licensing lead time and device/driver defects are outside this estimate. The project should be managed by exit gates, not a fixed date inferred from these provisional ranges.

### 3.2 First-build scope and deliberate deferrals

| Include in the first playable prototype | Defer until evidence justifies it |
| --- | --- |
| One Android phone, one Windows x64 PC, one game | Multi-phone multiplayer and multiple virtual pads |
| Real gyro with explicit calibration | Predictive steering and automatic mid-drive recentering |
| Landscape gyro/two-pedal mode first | Wheel-class emulation and force feedback |
| Touch steering/inward-brake comparison after gyro baseline | Accounts, subscriptions, stores, cosmetic themes |
| Authenticated LAN UDP plus reliable TLS setup | Internet remote play, NAT traversal, relay hosting |
| Timeout neutralization and independent output host | Background driving and always-on services |
| Input/latency diagnostics and cloud builds | Screen/audio streaming |
| Manual/QR connection path | Mandatory multicast discovery |
| Held-state buttons only where explicitly supported | Reliable gear-shift event protocol and broad button editors |

### 3.3 Deliverable checklist for the future implementation

| Deliverable | Completion evidence |
| --- | --- |
| Compatibility card and backend decision | Exact OS/game/hardware and SDK/license record |
| Protocol specification and vectors | Kotlin and C# agree on every field and rejection case |
| PC receiver and ControllerHost | Local exerciser, lease tests, forced-termination results |
| Android APK | Physical-device install/update, touch/sensor/lifecycle tests |
| Cloud build configuration | Repeatable artifacts with stable signer and version metadata |
| Connection setup | Pinned pairing, permission handling, UDP diagnostics |
| Installation notes | Narrow firewall scope, driver qualification, reboot conditions |
| Test evidence | Latency distributions, impairments, thermal sessions, user comparison |
| Known-limitations record | EOL prototype backend status, game scope, unsupported hardware |
| Recovery/uninstall notes | Neutral/disarm behavior, trusted-device revocation, own-rule removal |

### 3.4 Architecture decisions that require explicit review before changing

1. Replacing UDP state snapshots with a reliable ordered input stream.
2. Removing session authentication, age checks, or producer-health validation.
3. Increasing buffers/queues to hide overload.
4. Allowing automatic rearming after loss or app restart.
5. Using an EOL prototype driver as an unqualified production dependency.
6. Running normal gameplay with administrator privileges.
7. Introducing custom kernel development, WAN operation, or force-feedback claims.
8. Changing packet field meanings without a version/capability transition.
9. Automatically changing sensitivity/calibration while the player is steering.
10. Claiming measured game response from socket ping or backend submission alone.

### 3.5 Immediate next actions after this blueprint

1. Fill the open compatibility card: phone model/Android version, Windows build/architecture, first driving game, home network topology, and GitHub access.
2. Resolve the controller-backend acquisition/support track and budget before Android implementation expands.
3. Build the Phase 1 local-only controller exerciser and crash/expiry tests.
4. Build the Phase 2 phone-only diagnostic APK through the cloud workflow.
5. Connect those independently proven components only after their exit gates pass.

The order deliberately avoids building a polished mobile app around a Windows driver or game integration that has never been proven.

### 3.6 Primary-source references and verification notes

All links below were consulted on **28 October 2026**. Source material describes platform behavior; proposed packet layouts, timing limits, state machines, thresholds, and work estimates are original design choices in this document. Recheck driver signing/support and Android permission guidance before implementation and before release.

- **[S01] IETF — TCP specification, RFC 9293.** Reliable ordered stream semantics and transport behavior. <https://www.rfc-editor.org/rfc/rfc9293.html>
- **[S02] IETF — UDP Usage Guidelines, RFC 8085.** Application responsibility for congestion, message size, reliability, and checks. <https://www.rfc-editor.org/rfc/rfc8085.html>
- **[S03] Android Developers — Position sensors.** Game rotation vector behavior and drift/magnetic-field considerations. <https://developer.android.com/develop/sensors-and-location/sensors/sensors_position>
- **[S04] Android Developers — Sensors overview.** Requested sampling intervals, rate limits, lifecycle, and foreground considerations. <https://developer.android.com/develop/sensors-and-location/sensors/sensors_overview>
- **[S05] Android Developers — Handle multitouch gestures.** Pointer IDs, indices, and cancellation. <https://developer.android.com/develop/ui/views/touch-and-input/gestures/multi>
- **[S06] Microsoft — Comparison of XInput and DirectInput features.** Device/API differences and combined trigger behavior in legacy mappings. <https://learn.microsoft.com/en-us/windows/win32/xinput/xinput-and-directinput>
- **[S07] Nefarius — ViGEm end-of-life statement.** Retirement, archived client libraries, historical updater changes. <https://docs.nefarius.at/projects/ViGEm/End-of-Life/>
- **[S08] Nefarius — VirtualPad Framework.** Public commercial/business-partner availability statement; no pricing or SDK entitlement assumed. <https://docs.nefarius.at/projects/VirtualPad/>
- **[S09] Microsoft — Kernel-mode code signing requirements.** Virtual driver signing obligations and public-release requirements. <https://learn.microsoft.com/en-us/windows-hardware/drivers/install/kernel-mode-code-signing-requirements--windows-vista-and-later->
- **[S10] Microsoft Support — Windows Driver Policy.** Current signing-policy changes affecting older driver packages on in-scope systems; this blueprint does not adopt policy-disable instructions. <https://support.microsoft.com/en-us/windows/hardware/drivers/the-windows-driver-policy>
- **[S11] Microsoft — Virtual HID Framework.** HID source-driver architecture and kernel-mode implementation scope. <https://learn.microsoft.com/en-us/windows-hardware/drivers/hid/virtual-hid-framework--vhf->
- **[S12] Microsoft — Windows Firewall rules.** Application exceptions, rule precedence, and network policy behavior. <https://learn.microsoft.com/en-us/windows/security/operating-system-security/network-security/windows-firewall/rules>
- **[S13] Android Developers — Local network permission.** Android 16 opt-in and Android 17/API 37 enforcement and permission paths. <https://developer.android.com/privacy-and-security/local-network-permission>
- **[S14] Android Developers — ConnectivityManager.** Network callbacks, explicit network selection, and binding-related APIs. <https://developer.android.com/reference/android/net/ConnectivityManager>
- **[S15] Android Developers — Kotlin-first approach.** Official language recommendation and ecosystem support. <https://developer.android.com/kotlin/first>
- **[S16] Microsoft — .NET support policy.** .NET 10 LTS and requirement to remain on supported servicing updates. <https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core>
- **[S17] GitHub — Building and testing Java with Gradle.** Hosted build workflow, tool setup, and build artifacts. <https://docs.github.com/en/actions/tutorials/build-and-test-code/java-with-gradle>
- **[S18] Microsoft — XINPUT_GAMEPAD structure.** Axis/button/trigger representation. <https://learn.microsoft.com/en-us/windows/win32/api/xinput/ns-xinput-xinput_gamepad>
- **[S19] Android Developers — SensorEvent.** Sensor timestamps and their elapsed-realtime time base. <https://developer.android.com/reference/android/hardware/SensorEvent>
- **[S20] Android Developers — SystemClock.** Monotonic clocks and uptime/elapsed-time distinctions. <https://developer.android.com/reference/android/os/SystemClock>
- **[S21] Android Developers — Build from the command line.** APK build/signing and deployable test artifacts without the IDE interface. <https://developer.android.com/build/building-cmdline>

**Final release rule:** a playable prototype is accepted only after real input, actual driver behavior, freshness enforcement, and recovery are demonstrated on the selected phone/PC/game combination. A failed gate remains visible until it is fixed or the product scope is explicitly revised.


## Receiver0.3.6 implementation checkpoint — 1 November2026

Socket ingestion now uses a genuine dedicated synchronousReceiveFrom thread, with a modestAboveNormal priorityrequest. It copies exact-size datagrams into16preallocatedSPSC slots, release/acquire handoff, dropnew/nonblockingoverflow. A separate dedicatednormalpriority thread performs authenticatedadmission and outputpublication under the originalstate locks. This removes ingest dependence on asyncThreadPoolcontinuations and downstreamgatework; it doesnot prove or eliminate OS/GC/radiodelays. Sourcefreshness is evaluated atpost-lock/auth processingtime using original phone sample/sendtimestamps. No traffic/heartbeat/neutrallease renewal added. Stop closes socket and signalsconsumer; shutdown waits for in-flightworkercompletion before resourcesrelease. See RECEIVER_036.md for boundedlocalstage instrumentation, Desktopreport and validationlimits.
