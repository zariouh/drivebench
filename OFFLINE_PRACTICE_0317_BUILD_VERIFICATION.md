# Android 0.3.17 build verification

The Gradle debug unit tests, lint and APK assembly passed on 7 November 2026. The full run passed 205 tests across 23 suites with zero failures, errors or skips. The focused Kotlin/JVM run passed 60 tests. Lint reported zero errors and 15 findings matching the 0.3.16 baseline. An offline assembly check completed in 6.6 seconds using the restored Android build cache.

| Scenario | Automated check |
| --- | --- |
| Cold disconnected state | Touch steering, pedals and local render data are active. The publisher returns no sender snapshot. |
| Offline controller features | Both throttle directions, inward braking, gyro calibration and synthetic samples, neutral notch triggers and sensitivity settings are exercised. |
| Connection with a held contact | Connection attempts and arm generations retire contacts. The real encoder produces neutral axes until the coordinator grants authority and the user provides fresh input. |
| Disconnect or abrupt loss | Stop and release acknowledgement, the existing acknowledgement deadline and terminal session state are exercised. An abrupt loss clears contacts before practice resumes. |
| Unstable live link and manual Stop | Recovery retains touch ownership and enforces fresh epoch input. Manual Stop preserves the connected pause and Resume rules. |
| Input lifecycle | Touch cancellation and modeled foreground return require fresh contact. The connected publisher preserves source timestamps and focus evidence. |

The APK is Android Preview 0.3.17, code 20, package `com.drivebench.controller.preview`. APK Signature Scheme v2 verified with the existing Preview certificate. The verifier confirmed API 26 minimum, target 35, VIBRATE permission, archive integrity and the new code markers. SHA-256 is `8cb3ab7d71d588eb85ba7cc82b5aa3c3ec518b06ef5c660839634927457f4ef6`.

The source comparison confirms 829 protected baseline files are byte-identical. It also compares the protected Android input, settings, TLS and datagram source sections. The source includes the 14 new JVM regression cases and the existing receiver 0.3.10 code.

The JVM checks use the production input engine, session coordinator and packet encoder. They model connection and Android lifecycle events. Physical acceptance still requires launching on a phone with Wi-Fi off, trying the gyro and vibration motor, using the native settings and checking a real receiver through pairing, Stop, disconnect, recovery and app backgrounding.

Raw evidence is in `verification/offline-practice-0.3.17/`.
