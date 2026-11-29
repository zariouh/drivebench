# Coordinated 200 ms hold — build verification

4 November 2026. Candidate **Android Preview0.3.8/code11 + Receiver/Host/Core0.3.10**, capability4 with sourceHoldUs=200000. User-approved implementation is complete. Physical Windows/phone/game acceptance remains pending; the last installed0.3.7/0.3.9 pair failed physical acceptance.

| Check | Result |
| --- | --- |
| Receiver/network |146 passed, final run; original authentication/clock/recovery/Stop and native request lifecycle checks, repeated150ms source gaps and real120–150ms HostConnection bridge holds |
| Android JVM |72 passed;0failures/errors/skips in9Gradle suites; independent direct Kotlin/JUnit run also passed the same72cases (not counted twice) |
| Independent Core |21 passed, final run; tested Core DLL matches the packaged DLL |
| Android build/lint |testDebugUnitTest, lintDebug and assembleDebug successful;0errors/15warnings |
| APK identity |com.drivebench.controller.preview;0.3.8/code11;min26/target35;v2signature verified; existing Preview signer matches |
| Windows publish |Receiver and Host self-contained win-x64 publishes succeed; locked restores also pass |
| Packaged application payload |Core/Transport match tested DLLs exactly; rebuilt Host DLL matches publish output; all earlier runtime payload filenames retained |
| Dependencies |External NuGet versions/content hashes unchanged; local project-version lock references updated. Existing Android dependency versions retained |

APK bytes: 4592791; SHA256 `75a5942041de13aa740dcaa46422412e97c3d67f5e475ce22dff0a47c7841cd0`.  
Preview signer SHA256 `dc53ee70c0f322e8417a77c34e0dae4dcaf72806c34fa607e7742d30120f2c6c`.

The maximum active source lifetime is200ms across network admission, IPC bridge and independent Host/Core. Clock uncertainty/producer/delivery age consumes that source window.40ms packet admission and50ms producer/sensor checks remain; delayed/replayed/rejected/auth-invalid/status packets do not renew output. Successful new full-state input before expiry does not change epochs or neutralize. Exact source expiry still neutralizes, and post-challenge fresh authenticated recovery remains bounded. Stop/background/focus loss/actual cancellation/hard faults retain immediate release.

Touch continuity is tested with SessionCoordinator and ControlEngine together, including20recovery cycles without another DOWN, finger-up during recovery and Stop winning a late-grant race. Idempotent unpause and the resize-clear path are corrected; actual contact-clear reasons are bounded to8entries. A resize was a concrete code path that could force re-pressing, not a proven initiating event in the user's prior run. Native Android touch/layout and Windows ViGEm/game execution were unavailable on this Linux build host.

The independent150ms Host completion-progress watchdog and the periodic Wi-Fi disturbance are unchanged and unresolved. This candidate is intended to mask usable-input gaps within the approved hold window, not arbitrary long outages. A lost finger-release packet may leave the prior command active until usable new state arrives or the source deadline expires.

Detailed logs, XML results, diffs, source fingerprints and package hashes are under verification/hold-0.3.10/. Build tools/signing keys are excluded from the source checkpoint. No GitHub push, native driver test, physical success or Monect implementation claim is made.
