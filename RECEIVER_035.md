# DriveBench Receiver0.3.5 — preserve clock precision

Use installed **Android Preview0.3.4** with **Windows Receiver0.3.5**. Keep the existing driver. **No periodic network heartbeat is added.**

## Install

1. Close LFS and the PC receiver.
2. Extract the complete drivebench-wifi-windows-x64-0.3.5.zip into the existing receiver folder, replacing its previous files and preserving the executable path.
3. Open DriveBench.Receiver.exe and verify0.3.5. Start the receiver, scan a fresh QR with the installed phone0.3.4, approve, then Resume with fresh contacts.
4. Start LFS after controller attachment and drive normally.

The phone Connection details now identifies PC receiver version0.3.5. No Android reinstall, driver reinstall or development environment is required.

## Confirmed receiver defect

The old estimator replaced its precise clock estimate with a noisier eligible sample after three seconds. A deterministic reproduction has constant true offset, initial1ms RTT, then17ms outbound/1ms return. An actual25ms-old packet is rejected by the old40ms conservative admission check because the replacement unnecessarily widens its age bound to43ms.

The correction expands previous offset evidence by the existing500ppm allowance and intersects it with compatible new four-timestamp evidence. It retains useful precision without assuming symmetric paths. The witness now passes, genuine stale/future input remains rejected, disjoint intervals invalidate confidence and unrefreshed clocks still expire. This is a reproduced implementation defect; it does not establish the unique cause of every physical pause in the user's report.

## Epoch and source expiry

Expiry changes the authorized epoch before checking the next packet. Old in-flight input can then be rejected as Epoch. A regression confirms that ordering while retaining the original source-expiry reason. Epoch can be a consequence of stopping rather than its original cause.

Source lifetime starts at the phone sample. A55ms gap since the last accepted packet can legitimately exhaust a100ms lease when that sample was already45ms old. None is a rejection category, not zero-loss proof. Input/status totals are different transmission rates, not a loss percentage.

## Requested OS Wi-Fi lock

Priority3 is already implemented in the installed Android0.3.4. The user's held message confirms successful WifiLock acquisition. Source review confirms WIFI_MODE_FULL_LOW_LATENCY, non-reference-counting, foreground+connected ownership and release on background/disconnect/destruction. Native radio/driver effect remains unverified; the log does not establish radio buffering as the unique cause. See WIFI_LOCK_REVIEW_2026-11-01.md for exact integration and official sources. No redundant APK or duplicate lock is introduced.

## Verification

**67network checks and21core checks pass.** Coverage includes the old clock witness failing before/passing after, a two-minute alternating asymmetric clock trace, conservative source lifetime, stale/future/conflicting/expired clocks, Epoch-after-expiry, welcome version reporting, actual loopback pinned TLS/UDP, production Host bridge over a loopback stream, reverse feedback blocking, canceled sessions, recovery, EOF and replay behavior.

Self-contained Windows x64 publish/package checks pass; physical Windows/driver/Wi-Fi/game execution remains unobserved. Forty Android archive files are unchanged, with no new APK/test run. Historical49 Android JVM checks describe the installed0.3.4.

The original admission-driven feedback producer and independent bounded send worker are preserved. No heartbeat, synthetic source refresh, widened timeout or automatic re-arm is included. Existing100ms source/Host,40ms packet admission,50ms UI/sensor,150ms feedback/progress, authentication and explicit fresh Resume remain in force. Genuine delivery gaps can still pause input.
