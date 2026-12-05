# Android ART engineering trials

These tests were prepared from Phase 5 `eb7ca001c88193ea8c1a30ab0848fcd062ea318e`. They use API 35 Google APIs Android emulators on disposable GitHub runners. The version of the ART APEX and observed package compiler filter are saved with each run. No runtime configuration is changed on a physical device.

Run `Android ART engineering trials` on `improvement/phase5-android-runtime` and choose a scope.

| Scope | Measurement |
|---|---|
| `smoke` | The unchanged signed 0.3.60-minimal APK during an offline cold launch and UI activity, plus short authenticated instrumentation. |
| `components` / `components-long` | The actual sender pacer, packet encoder or gyro calculation with deterministic input and no network traffic. Each trial runs for 10 minutes or 30 minutes. |
| `package-launch` | Matching non-debuggable sender-helper controls with a normal Activity launch, with and without the effective `speed` filter. |
| `transport-launch` | The authenticated synthetic snapshot publisher with a normal APK launch, comparing the same non-debuggable compiler controls. |
| `trace-overhead` | Matching normal-launch sender helpers with the additional Perfetto session enabled or disabled. The application counters are enabled in both. |
| `trace-window` | A ten-minute authenticated transport trial with a 64 MiB in-memory Perfetto ring to preserve early runtime slices. |
| `gyro-offline` | The real cockpit's sensor callbacks and orientation calculations in offline practice with the emulator's virtual sensor. |
| `long`, `gyro`, `transport` | Authenticated UDP, feedback and TCP with the actual Receiver transport exercised against an in-memory test output. `long` uses injected touch through Android. `gyro` uses the emulator sensor and touch throttle. `transport` uses a test-owned snapshot publisher. |
| `lifecycle` | The existing Android instrumentation for pairing, automatic activation, backgrounding and connection retirement against the same peer. |
| `profile-training` / `profile-transport` | A bounded package-owned method-profile dump after authenticated touch, gyro or synthetic snapshot traffic. Android's ART shell command must support and allow the dump. |

The separate `Android Baseline Profile sideload probe` workflow checks packaging and compiler state for a small known profile. The probe APK's temporary signing key is local to that job. Artifacts contain measurements with bounded runtime activity and no test invitation, signing key or APK.

The existing compact recorder covers sender gaps, wake lateness, socket calls, feedback and warnings. With the engineering flag, `stages.csv` adds histogram counts and at most 128 retained exceptions per metric, including producer TIDs. Metrics use elapsed-realtime microseconds. ART's Perfetto compilation slices use nanoseconds and require a matching BOOTTIME clock. The reports flag ring overwrites and trace loss. A positive match still identifies the retained slices under partial coverage. A method-level `kind=Osr` slice and its child `Compiling OSR` describe one compilation. Actual handoff requires a separate runtime signal. Process-wide CPU and GC counters include fixture work. A failed trial's measurements describe the captured part of that workload and require explicit coverage checks before comparing them.

Build the regular minimal configuration with `-PdrivebenchMinimalDiagnostics=true -PdrivebenchWifiLowLatency=true`. The optional `-PdrivebenchArtEngineering=true` enables the engineering source sets and stage probes for debug builds. `-PdrivebenchArtNonDebuggable=true` is effective only with the engineering flag. The engineering Activity accepts shell launches under `android.permission.DUMP`. Its authenticated trial can only use the isolated emulator's fixture address. The Activity is excluded from the regular Preview and release manifests. All ADB commands that configure an emulator check the emulator transport first.
