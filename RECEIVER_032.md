# Windows Receiver 0.3.2 — keep input reception independent of feedback

Use this PC update with your installed **DriveBench Preview 0.3.3**. No new phone APK or driver is needed.

The latest screenshot shows **Input source deadline expired; UDP 99ms, valid 99ms, drop None**. The receiver had not processed another valid authenticated input packet for about 99 ms. That does not prove that nothing arrived at the network card, or establish a unique network/phone cause.

## Reproduced receiver bug and change

The previous input loop received and processed a control packet, then awaited the outgoing feedback send before receiving another packet. A delayed return-channel send therefore blocked fresh control reception and could cause source expiry even while the phone kept transmitting.

The regression test uses real pinned TLS and authenticated UDP loopback. With the previous inline send path, an artificial 90 ms feedback stall and valid 25 ms-aged phone snapshots caused the receiver to disarm. With the separated feedback path, it stays armed and admits fresh sequences during the same stall. This proves the software coupling and correction in that controlled case; it does not prove the user's physical pause has exactly that cause.

Receiver 0.3.2 sends feedback on a separate asynchronous worker. Input reception only publishes to a bounded latest-status channel and never waits for feedback transmission. One waiting status is retained; older waiting status is superseded. Feedback is paced at nominal 20 Hz, uses send-time timestamp/signing, and is tied to its session's cancellation token and identity. Closing a peer cancels its pending feedback without blocking a new peer. There is no unbounded queue, packet catch-up flood, wire-format change or added service.

The 100 ms original-source release, 50 ms phone freshness, 40 ms packet admission, clock/authentication/epoch checks and manual Resume remain in place. A real prolonged communication/scheduling gap can still release controls. The physical Windows pause is not yet confirmed fixed.

## Install

1. Close the PC receiver.
2. Extract **drivebench-wifi-windows-x64-0.3.2.zip** and copy **all files into the existing receiver folder**, replacing previous files. Keep DriveBench.Receiver.exe at the same path so the existing Windows Firewall exception applies.
3. Open that receiver and confirm its title says **0.3.2**. Start it, scan a fresh QR with the installed phone app **0.3.3**, approve and Resume. Start the receiver before launching LFS.
4. Drive normally. If it still pauses, the phone's existing Connection → Connection details report retains the receiver's reason. A recurring true processing gap needs further investigation; the test does not measure this phone's Wi-Fi or PC scheduling.

Actual evidence: **41 network checks and 21 core checks pass**; full win-x64 self-contained publish, package hashes/CRC and architecture checked. Read **RECEIVER_032_BUILD_VERIFICATION.md** for the before/after reproduction and verification limits.
