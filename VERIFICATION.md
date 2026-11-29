# Verification record — prototype 0.1.0

Prepared 29 October 2026. This record separates executable checks from hardware-dependent qualification.

## Build environment

- SDK: .NET 10.0.403, exact SDK pinned in global.json.
- Development host: Linux x64; Windows packages cross-compiled with Windows targeting enabled.
- Application target: Windows x64, self-contained .NET 10 runtime.
- Managed emulation dependency: Nefarius.ViGEm.Client 1.21.256, exact version and NuGet content hash retained in packages.lock.json.
- No signed kernel driver is included, installed, or tested by this build.

## Executed verification

- C# WPF application compilation: passed, zero warnings/errors at build verification.
- C# output-host compilation: passed, zero warnings/errors at build verification.
- Core verification executable: 21 checks, including a 10,000-report reorder/replay sequence; see included build logs.
- Windows x64 self-contained publishing: completed for application and output host.
- Fixed-size IPC round trips, malformed records, neutral arming, expiry boundary, stale/future/reordered input, epoch recovery, independent pedals, numeric clamps, nonfinite rejection, and applied-sequence accounting are exercised in the core checks.
- Package structure, Windows PE headers, dependency manifests, XML/XAML syntax, workflow YAML structure, and per-file SHA-256 sums are inspected during packaging.

## Provided but not executed successfully in this environment

The cross-process integration executable builds, but this environment blocks the Unix socket creation used by .NET named pipes on Linux. It failed at pipe creation with permission denied before it could qualify host behavior. This is not recorded as a passed integration test. It is scheduled in the included Windows GitHub Actions workflow.

The integration test checks actual named-pipe input, independent expiry, rejection of new data in a faulted epoch, neutral-epoch recovery, and clean host shutdown on EOF. Its shared-runner timeout tolerance is 160 ms; this is looser than the blueprint's 125 ms qualified-hardware objective, so passing CI alone does not prove the tighter objective.

## Pending on a real Windows machine

- GUI visual layout, mouse capture, keyboard focus behavior and five-second test behavior.
- Windows named-pipe security/access behavior and host supervision timing.
- Driver load/compatibility on the user's actual Windows installation.
- Virtual-device creation/detachment and native XInput readback.
- Neutralization after main-app/host crash and host suspension.
- Live for Speed 0.7G input mapping, especially independent pedal axes.
- Latency distributions under load and low-spec PC performance.

## Not implemented at this milestone

Android APK, sensor capture, Wi-Fi UDP transport, pairing/TLS, network authentication, game profiles, discrete button actions, virtual wheel force feedback, and a production-supported driver backend.

No GitHub Actions run has been claimed without a confirmed run result. GitHub installation was confirmed during development, but repository-operation tools were not exposed in this session; no user repository was created by this package-generation step.

The accompanying source and workflow are sufficient to reproduce the build once uploaded to a repository. Consult WINDOWS-TEST-CHECKLIST.md before treating this prototype as driver-qualified.
