# Receiver0.3.5 verification — 1 November2026, Africa/Casablanca

Final candidate: **Android Preview0.3.4 + Windows Receiver0.3.5**, without a new network heartbeat. Physical driving result pending.

| Executed check | Result |
| --- | --- |
| Final network build | Success;0warnings/0errors |
| Network checks | 67pass; actual pinned TLS/UDP and production Host bridge over loopback stream |
| Core checks | 21pass |
| Archived0.3.4 clock witness | Expected failure: actual25ms-old input falsely rejected after asymmetric three-second refresh |
| Corrected clock witness | Pass; source deadlines remain conservative |
| Receiver/Host self-contained win-x64 publish | Success; SDK10.0.403/runtime10.0.14; Host source/version0.1.0 unchanged |
| Android archive comparison | All40files unchanged; no new APK/Android test run |

Evidence is in verification/receiver-0.3.5. before/ preserves original Wire.cs, RemoteReceiver.cs, test program and handoff. Use build-final.log, network-final.log, core-final.log and final publish logs. Earlier pre-steering heartbeat work was withdrawn before delivery; final sources and this build contain no periodic status heartbeat. Source comparison verifies RemoteReceiver differs from the original only by the welcome version field.

Package verification checks CRC, per-file SHA256, required executables/runtime/ViGEm client, versioned dependency metadata and byte identity of the tested and packaged transport assembly. Receiver/Host shared files must be byte-identical except WindowsBase.dll, where the WPF implementation must replace the console facade. Final ZIP size/count/hash is in package-validation.json and the handoff.

Tests cover compatible offset intersection, original source lifetime, stale/future/conflicting/expired clock evidence, a two-minute asymmetric trace, Epoch as expiry consequence, version reporting and existing release/recovery/authentication behavior. No Windows WPF/driver/game execution, no GitHub Actions run and no physical pause resolution are claimed. Historical restricted-Linux native-pipe check was not rerun. All original freshness limits remain unchanged.
