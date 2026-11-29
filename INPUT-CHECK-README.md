# DriveBench InputCheck 0.1.2

This read-only companion compares Windows DirectInput and XInput state during a single steering test. It addresses a specific unresolved observation: DriveBench submits steering 32767 with matching XInput readback, yet Live for Speed's available X axis remains unchanged after controller reinitialization and a fresh game launch.

## Use

1. Close LFS, but **leave DriveBench and its ViGEmBus test host running**.
2. Extract this ZIP directly into the existing folder containing **DriveBench.App.exe**. All new executable and dependency files belong beside it. No existing application or host files are replaced. The `source` folder is reference material.
3. Double-click **Check-input-path.cmd**. Read its instructions and press a key to begin recording.
4. Return to DriveBench. Set **Steering +100%, Brake 0%, Throttle 0%**, then click **5-second game test** once. Complete this within the probe's 25-second recording window. There is no need to switch to LFS.
5. Wait for Notepad to open. Send the **SUMMARY** section and any preceding **ERROR** lines. The report is `%LOCALAPPDATA%\DriveBench\input-path-console.txt`. The next run overwrites it, so preserve a report before repeating a capture.

If the probe itself fails before its summary, send its error and exit code. Run it normally; no administrator launch or security-setting changes are requested. It relies on the already supplied self-contained .NET 10.0.14 runtime in the complete original Windows package.

## What it does

- Enumerates attached DirectInput game controllers, at most eight for sampling. Device instance names, product names and GUIDs are reported so we can distinguish devices.
- Creates a hidden top-level window belonging to its own process. Uses **background, nonexclusive** access to game controllers. It does not capture the mouse or keyboard, request exclusive access, create an emulated controller, send driving input, install a driver, or change calibration/axis ranges.
- Checks data-format, cooperative-level, acquisition and polling results. Failed state reads are reported as errors, never as valid zero reports. Reacquisition attempts are bounded to two per second within the recording period.
- Polls DirectInput and the four XInput slots every 50 ms for 25 seconds. Reports successful sample counts, axis-change events, min/max axis readings, XInput packet changes and error counts. Live logs are capped per device; summary counts cover the complete capture.
- Reads only whether an `LFS` process is present; it does not enumerate other process names, paths, credentials, or network data. Reports remain on the PC until you choose to send them.
- A separate 45-second watchdog terminates a hung reader. It owns no virtual-controller output. Manual closing only stops the reader, leaving DriveBench's controller ownership unchanged.

## Interpretation

| Result during a confirmed nonzero steering test | Meaning |
| --- | --- |
| XInput LX changes and the matching DirectInput X changes | Both APIs receive input in this x64 probe. Investigate game configuration, acquisition, per-process interception or game architecture. This alone does not identify the fault. |
| XInput LX changes; DirectInput returns errors or never changes | Investigate legacy API access/state, device identity and Windows/controller compatibility. Error codes distinguish failed reads from unchanging reports. |
| No XInput or DirectInput axis changes | The capture is inconclusive unless the five-second output is independently confirmed during its recording window. |
| No DirectInput device appears | The current probe cannot enumerate the controller through DirectInput. Do not assume that this proves the driver is missing: XInput and enumeration are distinct observations. |

The DirectInput coordinate range normally differs from XInput's signed axis range; we compare changes, not equality of the numbers. This probe is x64. A successful x64 read does not prove that a 32-bit game's API path or locally overridden DLLs work. Multiple connected controllers must be matched before interpreting cross-API differences. Trigger merging is a separate compatibility issue and is not a reason to ignore missing steering input.

## Verification

Prepared 31 October 2026. The reader is cross-compiled for Windows x64 using SDK 10.0.403. Local checks validate the native structure sizes and summary handling of unavailable/failed reads, repeated errors, unchanged samples, moving axes and independent ranges. Actual Windows DirectInput enumeration/acquisition and native reads cannot run on the Linux build host; those remain unqualified until the user's capture. Compilation or a summary self-test is not evidence that LFS compatibility is fixed.

The original app/host are unchanged. The user has already confirmed dry-run hold/release, the five-second reset, virtual Xbox attachment after installing ViGEmBus, Windows controller-panel steering movement, and matching simultaneous XInput pedal readback. LFS steering/pedal compatibility and abrupt-crash neutralization remain pending. Android UI/sensors, Wi-Fi transport and pairing remain unimplemented at this milestone.

## Dependencies and reproduction

The companion uses Vortice.DirectInput and Vortice.DirectX **3.8.3**, Vortice.Mathematics **2.1.0**, SharpGen.Runtime and SharpGen.Runtime.COM **2.4.2-beta**. These are user-mode bindings, not additional drivers. Exact resolved versions and content hashes are in the included `packages.lock.json`. Third-party licenses are bundled. The retired ViGEm backend remains only in the original DriveBench output host; this reader does not link or instantiate it.

Source is included under `source`, together with the original pinned SDK configuration and shared build settings. Reproduce from that directory using `dotnet publish src/DriveBench.InputCheck/DriveBench.InputCheck.csproj -c Release -r win-x64 --self-contained true`. The small ZIP omits runtime files already present, after verifying the published dependency manifest against the original Windows package. The full publish output can instead run independently.

Primary references used:

- https://github.com/amerkoleci/Vortice.Windows
- https://www.nuget.org/packages/Vortice.DirectInput/3.8.3
- https://learn.microsoft.com/en-us/previous-versions/windows/desktop/ee417921(v=vs.85)
- https://learn.microsoft.com/en-us/windows/win32/xinput/xinput-and-directinput
- https://en.lfsmanual.net/wiki/Options/Controls
