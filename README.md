# DriveBench

DriveBench turns an Android phone into a USB tethering or Wi-Fi controller for a Windows PC. Start with the [latest matched release](https://github.com/zariouh/drivebench/releases/latest) and the [Wi-Fi setup guide](WIFI-GETTING-STARTED.md). The Windows download contains both Receiver and Host. Android Preview pairs by QR and activates controls automatically when ready.

See the Windows execution and optional recording guide, the Android lifecycle and release guide, and the protocol contract. The records below describe earlier prototypes and experiments. [Windows execution](docs/WINDOWS-ARCHITECTURE.md) · [Android](android/README.md) · [Protocol](WIFI_PROTOCOL.md)

## Historical milestones

> Former candidate: Android Preview0.3.8 and Receiver/Host/Core0.3.10 use the user-approved200ms source hold and preserve live touches across brief network recovery. Read [HOLD_0310.md](HOLD_0310.md) and [HOLD_0310_BUILD_VERIFICATION.md](HOLD_0310_BUILD_VERIFICATION.md) before older release notes. Physical acceptance is tracked separately from automated checks.

## Historical correction: Android0.3.6 + Receiver0.3.8

See RECOVERY_038.md, RECOVERY_038_BUILD_VERIFICATION.md and DriveBench_037_run_findings_2026-11-02.md. Historical candidates below are superseded.

## Historical wireless candidate: Android0.3.5 + Receiver0.3.7

See [WIRELESS_RECOVERY_037.md](WIRELESS_RECOVERY_037.md) for installation and behavior, and [WIRELESS_RECOVERY_BUILD_VERIFICATION.md](WIRELESS_RECOVERY_BUILD_VERIFICATION.md) for actual validation. This is the coordinated automatic-recovery/input-render-separation candidate. The original100ms output-neutralization limit remains. Historical phase-one setup below is retained as reference; it is not the current next milestone.

> Historical: **Android Preview0.3.4 + Windows Receiver0.3.5**. Read RECEIVER_035.md and WIFI_LOCK_REVIEW_2026-11-01.md. PC clock precision corrected; no new heartbeat. Priority3 Wi-Fi lock already exists in installed0.3.4. 67network/21core checks pass; physical pause resolution pending. Earlier setup notes are historical.

> Historical: **Android Preview0.3.4 + Windows Receiver0.3.4**. Android Resume/ACK races are corrected in the production coordinator with49 compiled JVM tests, scoped Wi-Fi latency request and bounded pause timing. Physical driving stability remains pending. Read `PROJECT_HANDOFF.md`, `ANDROID_034.md` and `ANDROID_034_BUILD_VERIFICATION.md`. The original Phase1 instructions below are historical.


# DriveBench — Phase 1 Windows controller test

**Prototype 0.1.0 · 29 October 2026 · Target: Windows 10 x64, qualification pending**

This is the first PC-side development milestone for Munir's Android driving-controller project. It is a local controller exerciser, not the finished phone controller. No Android app, UDP listener, Wi-Fi pairing, accounts, or firewall changes are included yet.

## Start here: no development environment required

1. Download `drivebench-windows-x64.zip` and extract the **entire** ZIP into a normal folder.
2. Open `DriveBench.App.exe`. Leave the other files beside it, including `DriveBench.Host.exe`.
3. Keep **Dry run — no controller driver** selected, then click **Start test host**.
4. Set the sliders to modest test values, then hold **Space** or **HOLD TO SEND**. The bottom readout should show the report submitted by the separate host process.
5. Release Space/the mouse. The sliders and submitted output should return to zero.
6. Try **STOP / Esc**. All values should clear. Losing window focus also clears held input, except during an explicitly started five-second game test.
7. Tell the developer whether the app opens, whether the host starts, and the exact status text. If it fails, the useful log is `%LOCALAPPDATA%\DriveBench\host.log`.

The package is self-contained: it includes the .NET runtime, so running it does not require Android Studio, Visual Studio, or a .NET development SDK. A sufficiently compatible Windows installation is still required. Exact CPU/GPU and Windows build were deliberately left as runtime qualification items, not prerequisites for preparing this build.

**Dry run does not create a controller and cannot steer a game.** It tests the application, local IPC, and expiry/state logic only. Its readout says DRY RUN explicitly.

## Optional real-controller test

The second backend uses the archived **Nefarius.ViGEm.Client 1.21.256** user-mode library and an independently installed compatible, signed **ViGEmBus** driver. This is an experimental personal-prototype route, not a maintained production-driver recommendation. The driver is not bundled or installed by this program.

Official project and status:

- [ViGEm end-of-life statement](https://docs.nefarius.at/projects/ViGEm/End-of-Life/)
- [Official driver releases](https://github.com/nefarius/ViGEmBus/releases)
- [Official installation guidance](https://docs.nefarius.at/projects/ViGEm/How-to-Install/)
- [Managed package](https://www.nuget.org/packages/Nefarius.ViGEm.Client/1.21.256)

If you already have compatible controller software installed, first inventory its driver rather than reinstalling or removing unrelated components. Qualification must preserve Secure Boot, Memory Integrity and normal driver-signing enforcement where enabled. If Windows blocks the package, record the error and stop that backend test; do not disable protection to make the result appear successful.

After the driver has independently passed installation checks:

1. Restart DriveBench, choose **ViGEmBus — experimental Xbox controller**, and start the host.
2. Read the status. It should identify the real virtual device and eventually say **XInput readback matches** when the device's polled values match the submitted report.
3. Test steering, brake, and throttle separately at 0/25/50/75/100%, then test both pedals together. **No** automatic sweep is performed; you choose every test.
4. Keep the testing checklist open and record results. XInput success is not evidence that a particular game exposes its trigger axes independently.

On a backend error, the host logs the exception and closes. If the main app cannot get live report-loop progress, it terminates its own output host. Reopen the app to retry after addressing the cause.

## First game: Live for Speed 0.7G

Use the [official download page](https://www.lfs.net/downloads) and choose **OLD GRAPHICS / 0.7G**, not the newer graphics public test. The 0.7G listing has substantially lighter requirements. Start with the free demo, low graphics, one car, no AI, and keyboard/mouse input to establish basic PC performance first.

For a real-controller qualification, use the game's Wheel/Joystick settings and inspect the available axes. [Official controls manual](https://en.lfsmanual.net/wiki/Options/Controls). If the Xbox-compatible device is presented with a combined trigger axis in this game's input path, **separate-pedal qualification has failed**. Report that result; do not pretend two independent pedals worked. A different device/backend mapping may be needed later.

To observe test values while the game is focused, set modest slider values, click **5-second game test**, and switch to a windowed game. It sends those values for at most five seconds of healthy UI updates, then clears them. This mode deliberately continues through window deactivation. Ordinary hold-to-send does not. The independently enforced input lease still expires if the UI stops sending updates. This tool is a short input exerciser, not a replacement for playable phone control.

## What the release protection actually does

- The UI publishes a fresh, complete local report every 20 ms while running.
- Armed reports have an absolute 100 ms deadline on the Windows monotonic clock.
- `DriveBench.Host.exe` owns the device and checks expiry on a separate nominal 8 ms loop.
- After expiry, a new armed report in the old epoch is rejected. Recovery requires a new neutral epoch and deliberate hold/test action.
- Releasing controls, Stop, normal focus loss, and normal close request neutral output.
- A background supervisor watches actual output-loop completion progress. A host with no progress for 150 ms is terminated; this requires verified driver cleanup on owner death.
- Main-app death closes the pipe; the host attempts neutral and detaches. Actual Windows driver cleanup on crashes/termination must still be tested.
- A blocked host feedback write does not block its report/watchdog loop. Queued status is evaluated by its completion timestamp, not merely by receipt time.

These are soft real-time targets. No hard deadline is guaranteed on a frozen PC or in a blocked kernel. No driver-specific timeout/owner-cleanup behavior has been certified by this build alone.

## Local protocol and architecture

The two processes use a random-name, current-user-only Windows named pipe. No network ports are opened. The code uses a 40-byte local input record and a separate 40-byte local status record. These are **not** the architecture document's future 88-byte/80-byte authenticated UDP packets.

The local input frame contains magic/version/flags, sequence, send/deadline ticks, complete axes, and epoch. Only the output host writes the driver. The main UI sends no raw pointers, performs no native game injection, and does not install services or drivers. Button support and phone networking are intentionally absent at this milestone.

## Build from your GitHub account

You already have a GitHub account. The source archive includes the complete build workflow.

1. Extract `drivebench-phase1-source.zip`.
2. Create a private GitHub repository for the prototype, or connect GitHub in this conversation so repository setup can be handled with the appropriate access.
3. Upload the **contents** of the extracted `drivebench-phase1` folder to the repository root, preserving subfolders. Ensure the `.github/workflows/build-windows.yml` file is included; some file pickers hide dot-prefixed folders. Do not nest the entire project an extra level below the repository root.
4. Open **Actions → Build Windows PC test → Run workflow**. If it already ran on the initial push, inspect that run instead.
5. The workflow runs core checks, builds the host, runs dry-run tests across the processes, and publishes a self-contained Windows x64 application package.
6. When the workflow is green, download the **drivebench-windows-x64** artifact from that run. Extract it and launch `DriveBench.App.exe`.

Workflows use reviewed pinned action commits and .NET SDK **10.0.403**. Current GitHub plan limits and artifact retention apply. No signing secrets or account tokens are in this project. No repository or workflow run has been created in your account merely by generating these files.

The supplied Windows ZIP was cross-compiled in the development environment. You can test it directly without waiting for GitHub. The cloud workflow provides an independently repeatable Windows build/test route, especially for the named-pipe integration checks that the current development environment cannot run.

## Verification status and limitations

See `VERIFICATION.md` for the final build and test evidence. In brief: C# compilation and deterministic core tests are checked in the development environment. Native Windows GUI behavior, real kernel-driver operation, XInput readback, in-game behavior, and actual crash/suspension cleanup remain unverified until the Windows checklist is run. The development environment blocks the Unix socket transport that .NET named pipes would use there, so the cross-process integration executable is provided for the Windows workflow rather than mislabeled as locally passed.

The application executables are an **unsigned prototype**. Bundled framework/native components can have their own publisher signatures; those do not sign our application. Package checksums identify the exact files, but are not a trusted-publisher certificate.

The .NET version is a supported LTS runtime release; Microsoft's currently supported Windows 10 configurations are narrower than all Windows 10 editions. Running successfully on a particular Windows 10 machine and receiving official vendor OS support are different claims. This package makes the former a test outcome, not a promise of the latter. [Microsoft platform guidance](https://learn.microsoft.com/dotnet/core/install/windows).

## Next milestone

First report the driver-free result. Then qualify the real virtual-device path and separate pedals. Only after that do we connect a phone diagnostic APK and implement authenticated local networking from the blueprint. We are not waiting for CPU/GPU/build details before making this initial test available.
