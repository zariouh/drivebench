# Phase 10 Android real-time allocation audit

The accepted Windows dependency is Phase 9 Receiver 0.3.53, Transport 0.3.24, Core 0.3.16 and Host 0.3.34, with Receiver-only ReadyToRun and bundled .NET 10.0.14. The source baseline is `9bfdd248fa0cf941979ea9a9a76506450184defa`. Its Android files match the published Android 0.3.67-posture-reacquisition source `c727f6990268b582ea32c82df1389734d740f457`. The candidate is 0.3.68-android-allocations, code 78. The signed restoration build uses 0.3.67 source and code 79, above code 77 from the previously distributed restoration build. The application ID remains `com.drivebench.controller.preview`.

| Stage | Previous ordinary work | Phase 10 and retained work |
| --- | --- | --- |
| MotionEvent dispatch | A List and TouchPointer per pointer per event | Read indexed IDs and coordinates synchronously from the event with one adapter owned by the view. The adapter clears its reference before dispatch returns. Android supplies the events and still owns their storage. |
| Touch ownership and release | Map entries and boxed IDs on contact lookup, list copies to move or release while iterating | At most the two allowed roles occupy a compact indexed list. Scan physical event pointers without imposing a pointer count limit. Iterate and release in place by index while preserving order and authoritative UP/CANCEL. A new gesture still creates a Contact so contact identity and haptic edges remain meaningful. |
| Pedals, steering and engine output | Temporary PedalValues and repeated immutable Controls values | Adaptive math writes one input-owner scratch value. Reuse bit-identical immutable Controls and the neutral value, while still performing the existing brake-priority and gyro throttle latch logic. Changed values still need detached output. |
| Sensor events and quaternion work | Initial Quaternion, normalized Quaternion and a detached RotationSample, plus a normalized Quaternion in Center or filter evaluation | Store primitive rotation and the exact second-normalized gravity projection in one detached sample. The held-sample path uses that same projection. Ingestion and evaluation preserve the order of floating-point operations from both normalization passes. SensorEvent storage is never held after the callback. |
| Sensor mailbox and main delivery | An immutable sample identity plus metadata, published through a volatile slot. A reusable main Runnable is queued only when needed. | Keep the detached sample and existing mailbox. Callback timestamp, capture identity, ordinal, and subscription remain associated with the same measurement. Overrunning the mailbox can skip samples without mutating a sample the main looper still holds. |
| Input time and snapshots | Nullable touch timestamp and immutable PhoneSnapshot with fresh controls, generations and timestamps. Neutral settings publication could make a second snapshot with identical zero controls. | Use a primitive timestamp sentinel in ordinary dispatch and reuse unchanged immutable controls. Skip the redundant copy when already neutral. Keep the final coherent snapshot and its genuine input-owner freshness timestamp. Detailed recording retains its own diagnostic stamp/copy. |
| Sender planning | A new SendPlan per ordinary plan | A scratch SendPlan is owned by the UDP sender. Reset every field before use. Playback, activation, pacing and registration ordering are unchanged. |
| Sent-input history | LinkedHashMap with boxed sequence keys, new records and eviction iterators | Preallocate 128 entries with primitive fields. Register by arrival order and search by exact sequence from newest to oldest. Skipped sequence values consume no entry, duplicate registration replaces in place, and retirement clears lookup. Store independent proof fields and the original send timestamp before the sender can mutate its scratch. |
| UDP layout and send | Per-send packet array, ByteBuffer wrapper, header array and DatagramPacket data replacement | One sender-owned packet array, wrapper and DatagramPacket per session. Explicitly write header, protocol fields, zeroed reserved fields, and tag. Reuse after synchronous send returns. Android socket internals and native allocations remain unmeasured. |
| HMAC and feedback receipt | Per-packet Mac lookup, key spec and init. Per-status receive copy, header/tag arrays, wrapper, Feedback object. | One JCA context per direction per session, using the independently negotiated keys. Allocate and clear shared-with-no-other-worker digest/tag scratch once per worker, with constant-time comparison through MessageDigest.isEqual. Decoder uses offset and exact datagram length and stores fields in receive-worker scratch. Oversized datagrams cannot truncate to an accepted length. |
| Cryptographic provider | Provider-selected HMAC state, output and key copies | JCA specifies that doFinal restores initialized state. Conscrypt source still returns provider digest arrays and may allocate or reset native state. The public API cannot deterministically erase provider-owned key state. Application-owned decoded keys, scratch digests and comparison tags are cleared. Contexts live only for their session and are never transferred to a replacement worker. |
| Feedback evidence and lifecycle | Up-to-date immutable revision, proof and view publication | Retained. The existing volatile publication makes the view, proofs and timing one coherent snapshot. Changing only UI state or reusing mutable evidence could produce mixed epochs and timestamps. Status duplicate/replay filters and 150 ms freshness policies are retained. |
| TLS control channel | Frame-sized byte arrays on read and write, new reply JSON object per tick | Reuse bounded framing storage and a UTF-8 encoder per TLS loop, clearing scratch after each frame. Reuse the six-field tick reply while writing every field. JSON objects/strings, CharBuffer wrapper, some boxing, control request/ACK values and TLS provider buffers remain. Clock samples and the framing contract remain at the same boundaries. |
| USB availability and reconnect | Fresh interface enumeration, several intermediate lists and candidate deduplication, string-based IPv4 splitting | Stream the same live enumeration and retain unique matched/fallback results. Reuse the immutable selected identity only when fresh facts match. Parse canonical IPv4 without string lists. Keep the 500 ms availability check, ambiguity rules, framework queries, scope validation, routing and authenticated discovery. Framework lists and address strings can still allocate. |
| Cockpit view and readout | Format numbers even when visible readouts do not change. Recurring presentation and warning construction. | Format when the displayed integers change, reuse unchanged badge/message values and HUD notices, and retain live safety-state and time checks on every refresh. Complex status changes still create immutable UI values. |
| Render publication and Surface | New detached render and contact state on each input update and per-frame contact iteration | Skip unchanged graphical publications and reuse immutable contact snapshots across new states. Iterate existing contacts by index on the renderer. Keep new immutable snapshots for changed state and the existing surface cadence and generation checks. Renderer does not read the ControlEngine. |
| Haptics | Contact-list snapshot to find the pedal, already bounded effect/pulse work | Direct input-owner role lookup. Rare real pulse, generation cancellation, Android framework work and settings-related effect creation are preserved. |
| Compact and detailed diagnostics | Bounded primitive lanes for ordinary minimal recording, diagnostic stamps and live reports in optional modes | Preserve timing boundaries, sample populations, ownership and coverage. Compact pose formatting avoids a boxed nullable number. Slow/exceptional rows, optional record objects, input timestamps, and export allocation remain justified. No capture or profiling tools added to production. |
| Service and background | Stable scheduled runnable polls state and updates the notification on changes. Wi-Fi/availability callbacks are lifecycle scoped. | Existing startup, foreground service, notification and Wi-Fi request work retained. Reducing callback cadence or caching stale input was rejected. |

At 120 inputs/s and 40 feedback packets/s, the source change removes up to
432,000 packet-buffer allocations and 576,000 Java HMAC initializations per
hour. For 96-byte input it also avoids up to 43.2 MB/hour of packet/header byte
payload capacity. Eliminated feedback payload, header and comparison array
payload capacity is up to 17.28 MB/hour. These are nominal-rate estimates
before headers/alignment of Java objects and ART optimization. They do not
measure bytes allocated, provider activity, garbage collection, CPU, battery
or latency. Physical validation remains with the user.

[Java Mac reuse contract](https://docs.oracle.com/en/java/javase/17/docs/api/java.base/javax/crypto/Mac.html) · [Conscrypt OpenSSLMac](https://github.com/google/conscrypt/blob/master/common/src/main/java/org/conscrypt/OpenSSLMac.java) · [DriveBench wire specification](../WIFI_PROTOCOL.md)

The release gate uses production-variant functional tests and lint, verifies
APK identity, signer and source revision, and installs the signed candidate and
restoration package in place on an Android emulator. Emulator identity checks
cover app ID, private data path and first-install timestamp. They do not
measure gameplay or physically exercise the user's USB adapter and Windows
controller. Golden byte and HMAC vectors cover the protocol. No automated
benchmark, profiling, battery or allocation trace is part of the gate.

For physical validation, use the accepted Phase 9 Windows ZIP unchanged,
direct USB at 120 Hz, AC power on the PC and Battery Saver off on Android.
Check touch and gyro, flat-phone suspension, nonzero restoration, fresh pedal
gestures, Start/Menu, backgrounding and reconnect. Compare the existing
recordings for 0.3.67 and the candidate under comparable conditions. Group
sensor delivery and age, publication cadence and age, sender wake and socket
send, feedback freshness, transitions and recoveries, Windows arrival and
readback. Version 0.3.65 is a different reference because it lacks the Phase 8B
posture contract. Collection counts alone do not explain timing gaps.

Rollback is an in-place installation of the signed 0.3.67 restoration APK
(code 79). The old code 76 APK cannot normally be installed over code 78.
Keep the existing installation, settings and pairing in place.
