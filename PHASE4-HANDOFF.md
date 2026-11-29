# Current discovery baseline — physically confirmed 20 November 2026

Receiver 0.3.24 mDNS Target Preview / Host 0.3.20. Fix committed as `fc153bf0d4232d5caa9ffff0fb99c9a8832d47a3` on `fix/mdns-srv-target`. The user confirms this preview fixed physical local-PC discovery. Treat discovery as functional on the tested setup; restart and Wi-Fi address-change acceptance were not separately reported.

The SRV target now uses the Windows DNS hostname rather than an unresolvable custom hostname. Service identity, TXT metadata, TLS/trusted authentication and controller timing remain unchanged. Prior automated verification passed 69 focused discovery/trust/QR checks, independent multicast fixture resolution and Windows x64 cross-build/package checks. Fixture evidence is distinct from the user's physical confirmation. No production push or merge authorized.

Preview ZIP SHA-256: `ea48ec730d328976bca9dba1d1aae230112d164c87473a98dd64161619edf990`.

---

# DriveBench Phase 4 — trusted devices and connection UX

Preview packaging authorized by the user after Phase4 review. Branch `feat/trusted-device-ux`; do not push/promote main.
Parent feature commits: Windows f8f9942104b2ea36b4af3d2ca645dcf4eebb6fe9; Android f8922e2de4687490704c3b3f7f07596395495e22.
Packages: Receiver0.3.23 Trusted Devices Preview / Android0.3.37 code40 Trusted Devices Recorder Off / Host0.3.20 unchanged. Final packaging commits identify source.

Windows: separate Trusted Devices drawer; phone-supplied bounded/sanitized names and short public device IDs. Individual or all-phone revocation persists atomically under existing DPAPI protection. Removal is allowed only when disconnected, to avoid active-session disruption or trust disk I/O under the driving gate. Revocation racing a pending challenge is checked again at final admission. Names migrate on a successfully authenticated reconnect, and writes occur only when a name changes. Opening the drawer never calls controller/pairing APIs.
Android: three nearby/saved/unpaired groups, per-PC Forget with explicit local-only semantics, actionable failure guidance while detailed scrubbed errors remain in connection reports, dialog progress on the existing UI refresh. Saved PCs remain encrypted with the existing Keystore key; no trust-format or auth-protocol revision.

Invariants: Normal UDP admission; existing ingress; AboveNormal Windows output worker; Optimization A; 150ms genuine-completion watchdog; 40ms idle probes; 200ms source hold; 50ms phone freshness; 16ms fallback; default60Hz; exact sender/admission/Host/Core logic unchanged. Existing safe connection-menu Stop behavior remains; no disconnect is introduced by management UI.

Verification: Android274 JVM tests; lint0 errors/32 baseline warnings/no new warnings. Windows x64 WPF compile0 errors/0 warnings; persistent trust39 checks, QR13, discovery13, full network149, Core21, idle IPC and dedicated-worker lifecycle fixtures. Six alternating Linux fixture runs (3 baseline/3 candidate, 2s per workload) all passed safety checks; CPU/allocation/latency varied substantially, so native performance equivalence remains unproven. See Phase4 report/logs for measurements and platform limitations. Initial Android name collision/recursive-inference compile errors were corrected; intermediate3 new lint warnings fixed with resources. No assertions, safety limits or timeouts changed.

Limitations: Linux/JVM tests do not validate native Windows DNS-SD/DPAPI/ViGEm, Android NSD/Keystore/UI rendering or physical CPU/latency. Same Phase3 IPv4/multicast restrictions; a PC DHCP address change while listening requires Receiver restart. Legacy Android NSD may need screen reopen. Existing credential/certificate validity rules remain; changed cryptographic identity requires QR. First native acceptance is still pending. No Phase5 work.
