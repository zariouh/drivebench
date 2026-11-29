# Phase 3 — Local PC discovery

Windows Receiver 0.3.22 / unchanged Output Host 0.3.20 / Android Preview 0.3.36 (code 39).

This phase adds discovery and selection only. It does not implement automatic connection, automatic arming, network-range scans, controller changes or Phase 4.

## Baseline and identity

Phase 2 source was restored from the saved source-and-verification ZIP, SHA-256 `1d4b37b79ac581b4e8849fbe41899a46ae3df4b3a1087d47f4f2e52257cf62c4`. Original commits are Windows `6f074e669655a37cfb9c4d84170fb8ad2e1cb889` and Android `f84bc381b4016cffe6f20ff9ef1c0c018cfeb5a2`. The recovered file trees are separately committed as local baseline snapshots, then changed on `feat/local-pc-discovery` branches. The original archive remains the rollback reference; its prior Git history was not contained in the archive.

The existing QR-verified TLS certificate SHA-256 fingerprint is also the public discovery identity. It remains stable with the Phase 2 installation certificate. Discovery metadata never replaces a saved pin. A changed certificate is a different, unpaired identity.

## Windows advertising

`ReceiverDiscovery` uses Windows `dnsapi.dll`: DnsServiceConstructInstance, DnsServiceRegister and DnsServiceDeRegister. No Bonjour service, package dependency, extra application socket, polling loop or dedicated application thread is installed. The OS handles mDNS queries.

The service type is `_drivebench._tcp.local`. Instance and SRV host labels include 128 bits of the public fingerprint to distinguish equal computer names. The full 256-bit identity is in TXT. SRV advertises the actual control listener port; A records use the selected listener's IPv4 address and interface index. Registration explicitly disables unicast DNS.

TXT fields are exactly:

| Field | Value |
|---|---|
| `id` | Lowercase 64-character public certificate fingerprint |
| `pv` | `1`, existing control framing version |
| `auth` | `2`, Phase 2 persistent-authentication capability |
| `name` | Bounded OS computer name; control and formatting characters removed |

No invitation, phone ID, reconnect credential, session key or input packet is advertised.

Native registration ownership is retained through asynchronous callbacks. Closing during a pending registration waits for its result and removes any late successful registration. A bounded shutdown wait never frees memory still owned by a pending native operation; that operation stays rooted until its callback or process exit. Native callback instance copies are freed separately. Discovery shutdown is awaited only after the existing Receiver/output retirement path, so it cannot delay that safety path.

Network-change notifications withdraw the advertisement when the selected bound address disappears. The same address returning can register again. If DHCP assigns a genuinely different address while Receiver is running, **restart Receiver**: its existing TCP and UDP listeners are bound to the old selected address. This phase does not rebind active network sessions. After restart, the certificate identity is retained and Android can discover the new address without pairing again. Existing network-worker faults can also require reopening Receiver.

## Android browsing and selection

`LocalPcDiscovery` uses NsdManager, not raw multicast sockets. It is lazily initialized only for a visible, offline connection interface. It stops on dismissal, category hiding, backgrounding or starting a connection. Established sessions do not browse. The application creates no discovery thread or repeating timer.

Android 13+ browsing is scoped to the selected non-VPN Wi-Fi Network. Android 14+ service-info callbacks track address/TXT changes and disappearance. Android 8–13 use bounded serialized one-shot resolution. On those older releases, reopen the connection interface if an address changes without a lost/found event; an outstanding legacy resolve cannot be forcibly cancelled before the platform provides that API. Retired callbacks are fenced with discovery generations and per-service serials. Wi-Fi changes reset the directory and discovery scope.

The adapter tracks at most 32 service instances and a legacy queue of at most 32 items. The directory rejects malformed identities, TXT data, invalid ports and non-private/non-numeric IPv4 endpoints. Friendly names are display-only. Duplicate names remain separate identities; duplicate advertisements of one identity are combined. Old-generation loss/resolve callbacks cannot remove or reinsert current entries.

The connection dialog and Control Center Connection page show saved matches first. Unknown PCs require the clearly labelled Pair new PC / QR action. No discovered unknown PC is directly connectable. Existing saved endpoints remain available as explicitly labelled last-known/manual addresses when not currently discovered. These rows are not claims of availability. Existing manual reconnect, address editing for the last connected PC, QR paste and scan remain available.

Tapping a saved row selects only its endpoint. `SavedPairing.discovered` chooses the existing credential by the saved full fingerprint, retains the original pin and phone identity, and then uses the unchanged Phase 2 pinned TLS and fresh challenge-proof handshake. The endpoint is persisted only after successful authentication. Discovery cannot arm controls; the ordinary neutral proof and explicit Resume remain required. A forged name or fingerprint advertisement can cause a failed connection or denial of discovery availability, but cannot authorize an unknown certificate or obtain a credential before pin verification.

## Multiple-PC encrypted storage

Android now retains up to 16 independent PC records, with most recently authenticated first. The same no-backup AtomicFile path, Android Keystore alias, AES-GCM key, nonce handling and authenticated envelope are retained. A schema-2 Phase 2 record is read without losing its credential and is written as a bounded schema-3 list on successful authentication. Duplicate pins and malformed/oversized records fail closed. The encrypted read limit is 32 KiB. Forget last connected PC removes only the most recent local record; Windows revocation is unchanged.

No plaintext preferences, new secrets in exports, or automatic new trust are introduced. A failed authentication does not update a saved address. A failed save does not update the in-memory trusted list.

## Permissions and compatibility

The app still targets SDK 35 with minimum SDK 26. Added permissions are normal `ACCESS_WIFI_STATE` and `CHANGE_WIFI_MULTICAST_STATE`. There is no new dangerous runtime permission or location/SSID scan. Older Wi-Fi stacks get a scoped multicast lock; current foreground releases use the system's multicast management. A future target-SDK 37 upgrade must revisit Android's local-network permission/picker policy; it is not part of this phase.

Windows needs the built-in DNS-SD exports and enabled mDNS support. Firewall, AP client isolation, multicast filtering, enterprise policies and VPN configurations can prevent discovery. No security settings or firewall rules are changed automatically. Manual/QR fallback works when the control/data path remains reachable; it cannot bypass blocked TCP/UDP or LAN isolation. This release retains the existing IPv4 communication architecture and does not add IPv6 control support.

## Verification and native acceptance

The focused .NET suite checks public advertisement data, names, identity/port changes, native Win64 request layout, pending/failed registration and deregistration ownership. Kotlin tests check multiple/equal names, changed endpoints, loss/rediscovery, retired events, malformed/null TXT data, bounded directories, spoofed identities, cached/manual endpoint selection, encrypted multi-PC records and Phase 2 migration. Existing authentication, protocol and controller tests remain unchanged.

Tests using injected registration tasks and a JVM directory are **not native mDNS interoperability tests**. This Linux environment cannot execute Windows DNS registration or Android NSD/Keystore providers. Verify on the actual phone and PC:

1. Keep the old app/folder. Update the signed Preview in place and launch the new Receiver normally in a separate folder. Click Start receiver. Its discovery status should report registration success.
2. On the same Wi-Fi, open Android Connect or Control Center → Connection. A previously paired PC should appear with its saved identity. Tap it; no QR or approval should be needed. Verify it remains paused until Resume.
3. Disconnect, close/reopen the connection interface, then toggle phone Wi-Fi off/on while stopped. Verify disappearance/reappearance and a fresh disarmed reconnect.
4. Restart Receiver at a new local address if practical. Its saved identity should match the newly discovered address. With a second PC, QR-pair it once and verify separate rows even if friendly names match.
5. If discovery is unavailable, use a saved/manual address or QR. A different PC/certificate must never be silently trusted. An occupied Receiver must retain its current phone.

Do not alter the 150 ms watchdog, 200 ms source hold, 40 ms idle probes, 60 Hz default UDP, 50 ms Android freshness guard, priorities or controller behavior for these tests. Phase 4 has not started.

## References

- https://learn.microsoft.com/en-us/windows/win32/api/windns/nf-windns-dnsserviceregister
- https://learn.microsoft.com/en-us/windows/win32/api/windns/ns-windns-dns_service_register_request
- https://learn.microsoft.com/en-us/windows/win32/api/windns/nf-windns-dnsserviceconstructinstance
- https://developer.android.com/develop/connectivity/wifi/use-nsd
- https://developer.android.com/reference/android/net/nsd/NsdManager
- https://developer.android.com/privacy-and-security/local-network-permission
