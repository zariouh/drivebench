# DriveBench 0.4.0 development verification

For this branch use the [native checks and evidence limits](native/README.md) and the [Windows workflow](.github/workflows/native-windows.yml). The results below describe the earlier managed baseline.

The reference for the cleanup is experiment/db11-precision at 6d533d2a23172ae70e23e8f0ee7100c9e5971ddb. The earlier physical results apply only to the experimental software.

## Local checks

- Android preview release unit tests passed across 18 selected classes (100 tests). Coverage includes rate selection, bounded early wakes, digital ownership, handbrake, freshness, neutralization, haptics, gyro, cockpit geometry and connection failures. Debug instrumentation sources compiled.
- The .NET 10 Release builds on Linux covered the Windows Receiver, Controller Host, desktop app and four test projects. The XAML checker covered all six files.
- Core checks and selected integration and network fixtures covered immediate selection, digital transitions, deadlines, output recovery, native event signaling, preparation, status delivery, TLS acknowledgements and authenticated loopback at all four rates.
- Source review checked the startup preparation paths, operational status and watchdog mappings, product versions and upgrade identities against the reference.

## Repeat a focused subset

From the repository root with the pinned .NET SDK, JDK 17 and Android SDK available, run

```sh
dotnet build src/DriveBench.Receiver -c Release
dotnet build src/DriveBench.Host -c Release
dotnet run --project tests/DriveBench.Tests -c Release
dotnet run --project tests/DriveBench.Integration -c Release -- --movement-wait
dotnet run --project tests/DriveBench.NetworkTests -c Release -- --preparation
dotnet run --project tests/DriveBench.NetworkTests -c Release -- --udp-rate-loopback
python3 scripts/check-receiver-xaml.py
cd android
bash gradlew -PdigitalTouchFixture :app:testPreviewReleaseUnitTest --tests '*ChangeWakeTest' --tests '*DigitalInputTest' --tests '*InputFreshnessTest' --tests '*HandbrakeTest' --tests '*UdpPacingTest'
```

## Scope

These checks do not establish physical USB latency, Windows scheduling, native WPF rendering, ViGEm or XInput driver behavior, hardware haptics or signed installation upgrades. No distribution packaging or device testing was performed.
