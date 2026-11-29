# Offline Practice in Android 0.3.17

DriveBench starts with local touch controls ready to use. The header shows Offline Practice and the status tells the user that no controls are sent to a PC. The existing control surfaces, percentage readout and settings provide the practice experience. Gyro uses the existing Center action and sensor subscription. Neutral haptics use the existing touch observer and motor settings.

| Link state | Local controls | PC transmission |
| --- | --- | --- |
| Disconnected or terminal connection failure | Practice input and readout | No sender snapshot |
| Wi-Fi selection, pairing or authentication | Paused while the attempt proceeds | Session setup |
| Established session awaiting activation or stopped | Paused with the existing Stop and Resume workflow | Neutral and control signalling |
| Arm pending | Local input after Resume | Neutral until the PC grant |
| Driving or recovering | Current gesture follows the established session rules | Existing authority, epoch and freshness checks govern input |

## Local state and session authority

LinkView derives practice eligibility from its existing connection, stage and phase. ControlEngine reuses its remembered arm generation to mark the practice boundary and clear contacts once when entering or leaving it. MainActivity calls the same input owner every 16 ms for local rendering and gyro updates. InputPublication produces a PhoneSnapshot only for an established PC session. The normal touch timestamp is consumed on each touch-mode tick, including practice.

Pairing and reconnect start by pausing the engine, releasing contacts, cancelling queued haptics and resetting practice gyro calibration. This happens before the connection attempt starts. The provisional session has a connecting stage before PhoneLink publishes it. On admission, the existing neutral acknowledgement, Resume and fresh arm generation still govern the first live input. A grant clears touches from the preceding generation, including ones made while waiting for the grant.

The explicit Disconnect action waits for the existing Stop acknowledgement unless the PC has already acknowledged release. PhoneLink blocks arming while that request is pending and closes the sender and sockets before publishing the terminal state. Transport failure uses the established teardown and receiver lease. Receiver teardown disarms the output when it observes control-channel closure. On an unreachable link the receiver's existing source hold bounds retained input.

A still-active recovery stays in its PC session and keeps the established gesture ownership. Practice becomes available when that session ends. Background and touch cancellation clear contacts through the existing lifecycle paths. A foreground return binds the actual link state before resuming the input loop.

## Source and checks

- ConnectionPolicy.kt derives practice eligibility and renders the existing status and action labels.
- ControlEngine.kt binds the local engine to the link or practice boundary.
- InputPublication.kt builds sender snapshots for established sessions.
- MainActivity.kt wires the new state into startup, the input loop and the existing controls, menus and readout.
- PhoneLink.kt orders session retirement and the Stop acknowledgement path. Connection reports use the input owner's current touch-reset history.
- ConnectionPolicyTest.kt and OfflinePracticeTest.kt cover status, state transitions and packet values. The Android build configuration identifies version 0.3.17.

The JVM checks exercise real control and session models, the haptic trigger observer and the packet encoder. The source comparison covers the gesture math, touch handling, native haptics, input timestamp limits, settings and background lifecycle. It also compares the TLS authentication and datagram loops, the receiver source and the coordinator's activation and recovery rules.

Device checks cover cold launch with Wi-Fi off, physical gyro and motor feedback, settings interaction, and a live receiver run through held-touch pairing, Stop, disconnection and recovery. The build verification file records the automated results.
