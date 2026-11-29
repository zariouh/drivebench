# Windows qualification checklist

Version 0.1.0 — leave untested items blank. A compiled build is not a hardware test.

## Driver-free first run

- [ ] Extracted the full Windows package and launched DriveBench.App.exe as a normal user.
- [ ] Dry-run host starts; status explicitly says no virtual device/game input.
- [ ] Hold-to-send updates steering/brake/throttle readouts independently.
- [ ] Space release and mouse release return all values to zero.
- [ ] Stop/Esc clears values and requires a deliberate new hold.
- [ ] Ordinary window deactivation clears output.
- [ ] Five-second test ends and clears output, including after switching windows.
- [ ] Closing the app leaves no DriveBench.Host process running.

## Optional real virtual-controller backend

- [ ] Verified official signed driver package/provenance and current loading state.
- [ ] No Windows security protections were disabled.
- [ ] Real backend attaches exactly one device, with a standard-user process.
- [ ] XInput readback matches at neutral and each steering endpoint.
- [ ] Brake alone reads 0/25/50/75/100% approximately (8-bit quantization).
- [ ] Throttle alone reads those values independently.
- [ ] Both triggers can simultaneously read full input in XInput.
- [ ] App close clears/detaches the virtual device.
- [ ] Force-terminating the MAIN app clears/detaches the output through host EOF handling.
- [ ] Force-terminating the HOST clears/detaches the driver-owned controller.
- [ ] Suspending the main app allows the host to expire; resuming does not restore held input.
- [ ] Suspending the host is detected by the main supervisor and cleanup succeeds after termination.
- [ ] Any nonzero input after owner death is recorded as a failed gate, not ignored.

Use the architecture's nominal 100 ms input expiry, 125 ms qualified watchdog objective and separate 250 ms supervised-host-recovery objective when collecting timing evidence. The integration executable tolerates 160 ms on a shared CI runner to detect gross failures; passing that test alone does not prove the tighter hardware qualification objective.

## Live for Speed 0.7G

- [ ] Keyboard/mouse solo driving is smooth enough at low settings.
- [ ] Device appears in Wheel/Joystick settings.
- [ ] Steering is an analog axis.
- [ ] Throttle and brake can be bound as separate axes in this actual device/game path.
- [ ] Both pedal bars can move independently; a combined legacy axis is not accepted as success.
- [ ] Five-second test can be observed in a windowed game and ends at neutral.

## Result to send back

Copy the backend name, exact status/error text, which check failed, and whether the dry-run worked. The host log is `%LOCALAPPDATA%\DriveBench\host.log`. Exact PC model/build remains optional unless an observed failure makes it relevant. Do not remove unrelated drivers in order to finish this checklist.
