# Phase 5 stability candidate

Receiver 0.3.40 and Host 0.3.31 use the published Phase 4 commit `28cb456a417c26e53ea833b5eb87c95bff4676ec` as their base. The Windows change closes a UDP retirement race. The Android application and the existing Android 0.3.60-minimal APK remain compatible.

## Shutdown

In Phase 4, the last UDP worker completed a promise from its own exit epilogue. The continuation could run while that worker still reported itself alive. A test that holds both real workers after their socket and callback cleanup reproduces the old promise state. Phase 5 signals completion only after a dedicated, short-lived retirement thread has joined both workers and released the private wake event. USB removal signals ingress stop before closing the shared socket. The existing shutdown deadline, safety policies, and shared socket ownership remain in effect.

## Testing a physical session

Extract this ZIP into a separate folder and launch **tools\Run-DriveBench-Application-Trace.cmd**. Choose **B**. This uses dedicated IPC in both directions, dedicated Receiver feedback, disabled Receiver tiering, and the existing optimized Host loop with default Host tiering elsewhere. Use your current Android 0.3.60-minimal app and saved pairing. Play normally over your existing connection. Stop gameplay before exporting the Android diagnostics or closing Receiver to finish the compact Windows files. Save the matching folder if you noticed an interruption.

To roll back, close Phase 5 and open the separate Phase 4 extraction in B. Keep your saved pairing. The ordinary DriveBench executable and the asynchronous-feedback comparison remain available.

## Measurement scope

The engineering Windows jobs use an authenticated TLS/UDP peer, real Windows pipes, the Receiver transport, and a separate production Host using the dry-run backend. The phone fixture shares the Receiver workload process. Receiver resource figures therefore include the fixture, and Windows presentation is outside the timed workload. The portable release is built with minimal application diagnostics. Its package excludes the engineering-only five-minute recorder and EventPipe collector. The test helper samples bounded in-memory histograms and exports at orderly shutdown. Process and managed-memory observations are snapshots. Warming, JIT caches, and GC can change them between windows.

Application timestamps cover the Android event callback, internal processing, network and output stages where the recorder retains matching identities. The Android and Windows clocks need a fresh authenticated offset interval before comparing absolute timestamps. A same-machine injected event measures software timing through the test pipeline. Physical touch or sensor acquisition, game processing and display response require physical observation.
