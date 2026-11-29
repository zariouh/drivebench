# DriveBench startup diagnostic — 0.1.1

This companion probe diagnoses a failed ViGEm startup. The original host.log may contain only earlier dry-run sessions: the original host writes its normal startup marker after backend construction, and the main app hides the host's stderr. A normal managed exception should still be logged, but a process failure or termination can bypass that handler. The missing entry alone does not prove that a driver is absent.

## Run it

1. Close DriveBench.
2. Extract this ZIP. Copy its four `DriveBench.Diagnose.*` files and `Diagnose-controller.cmd` into the **same folder as your existing DriveBench.App.exe**. Keep all original files there.
3. Double-click **Diagnose-controller.cmd**. No administrator launch is required.
4. Send the last lines shown in the console, or a clear photo of them. The script also opens its captured output in Notepad after the probe exits.

The probe uses the .NET runtime, DriveBench.Core.dll, and Nefarius.ViGEm.Client.dll already in the original complete Windows package. Do not launch it from this extracted ZIP's folder by itself. Do not copy the `source` folder into the application folder.

This check installs no driver and changes no Windows security settings. It briefly attempts to create a virtual Xbox controller, submits **only neutral input**, checks native XInput readback, and disconnects. A separate timeout ends a hung probe after 15 seconds. A timeout or native crash cannot guarantee successful driver cleanup; the probe sends no driving commands. Close games before running it.

The console capture is `%LOCALAPPDATA%\DriveBench\diagnostic-console.txt`; it is overwritten on each run and includes stderr and the exit code. The stage log is `%LOCALAPPDATA%\DriveBench\diagnostic.log`; it appends across runs. Send the console capture from the current attempt. If Windows prevents the executable from launching, send that Windows message instead; do not disable security features.

## Verification and limits

Prepared 31 October 2026. The C# companion is cross-compiled for Windows x64. Its intentional managed-exception self-test is executed on the build host; real Windows driver creation and GUI behavior remain untested here. The existing core checks are rerun. This probe is a diagnostic addition, not a confirmed fix for the user's ViGEm startup failure.

The user has confirmed that the original Windows dry-run host starts, the hold-to-send/release reset works, and the timed test returns to zero/Idle. That does not yet qualify virtual-controller behavior, watchdog crash cleanup, networking, or a game.

The linked backend remains the prototype's retired ViGEm client 1.21.256; all original licenses and notices continue to apply. No kernel driver is redistributed. Complete source for this diagnostic addition is in `source`; it is built inside the original source tree as `src/DriveBench.Diagnose`, with the original `global.json`, `Directory.Build.props`, Core project, and Host/Backends.cs.
