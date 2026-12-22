# DriveBench 0.4.0

DriveBench turns an Android phone into an Xbox controller for Windows games over USB tethering or a local network. This is the stable **development** baseline. The consolidated code has automated coverage and has not been physically validated.

## Getting started

Follow the [connection and driver guide](WIFI-GETTING-STARTED.md). Windows uses the portable DriveBench.exe launcher, a WPF Receiver and a separate Controller Host. Android can reconnect to a trusted PC or scan a new pairing QR. Keep controls neutral during activation.

- **Racing** supports Touch and Gyro steering, independent pedals and a configurable momentary handbrake.
- **Simulation** provides two pages of mapped buttons. Saved cockpit preferences and button assignments carry forward.
- **Control Center** provides Steering, Pedals, Cockpit, connection and diagnostic settings, and Help & About. The default control update rate is 120 Hz. Higher rates can increase battery use.
- **Troubleshooting** is available through Android connection details and Windows Diagnostics. Review network and device information before sharing a report.

## Development

Use separate branches for new work. Read the [change log](CHANGELOG.md), [Android notes](android/README.md), [Windows architecture](docs/WINDOWS-ARCHITECTURE.md), [protocol](WIFI_PROTOCOL.md) and [verification instructions](VERIFICATION.md). Earlier milestone and handoff documents describe their respective versions.

The [experimental checkpoint](https://github.com/zariouh/drivebench/tree/6d533d2a23172ae70e23e8f0ee7100c9e5971ddb) preserves the measurement tooling and research history. Do not transfer its timing estimates to this baseline.
