# Cockpit First, connection status

Android Preview 0.3.19 puts the connection state and its actions in a single compact slot. The offline Connect action has a quiet teal surface and a Wi-Fi icon. Offline Practice remains visible while local driving is available. A link that ends with an error adds Link issue and retains its reason in the footer.

| State | Top strip |
| --- | --- |
| Disconnected | Connect and Offline Practice |
| Pairing in progress | Connecting, Verifying, Awaiting PC or Syncing |
| Healthy session | Connected or Dry run |
| Recoverable interruption | Recovering |
| Delayed return feedback while driving | Feedback lag |
| Link ended with an error | Connect and Offline Practice · Link issue |

Status chips have 48 dp touch height and a 30 dp visual surface. Their accessible labels announce the current state and connection options. While offline, Connect offers existing QR, paste and remembered-PC actions. In-progress attempts offer details and cancellation. A session offers details and safe Disconnect. The activity checks the live view before launching pairing actions and starting an attempt. Opening the connection menu during a session retains its established safety pause.

The policy derives every status from the existing link view and feedback freshness. The PC receiver, transport, authentication, reconnect implementation, drive controls and safety rules are byte-identical. The disconnect action still uses the Stop acknowledgement path. Test coverage includes actual recovery and fresh epoch validation in the existing coordinator tests.

The Gradle debug assembly, lint and 207 JVM tests in 23 suites passed. A separate run passed 49 focused tests. Lint returned zero errors and 15 matching baseline warnings. An offline rebuild and the existing Preview signature verified. The source comparison checked 905 protected files. The APK SHA-256 is `3e79131bfc2fe2baec4ea1901f67f28df69b8dc06a97a03224e109ae82104574`.

The compact landscape budget uses a 480 × 270 dp model with 32 dp of total horizontal insets and default font size. Actual Android rendering, focus transitions and phone-to-PC interaction still need a device run. Evidence is in `verification/cockpit-connection-0.3.19/`.
