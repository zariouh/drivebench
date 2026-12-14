# Receiver 0.3.59-preview · Windows x64 candidate

## Downloads and provenance

Use one package at a time. Sign into GitHub with access to the repository. Download and extract the ZIP once to a new folder, then run the root `DriveBench.exe`. The artifacts are staged until 13 January 2027, subject to GitHub retention. No release was published.

| Package | Source | SHA-256 |
|---|---|---|
| [Candidate ZIP](https://github.com/zariouh/drivebench/actions/runs/49273747912/artifacts/16743876908) | [ea65bc1b24e1efc38cde861575972b4d9f050335](https://github.com/zariouh/drivebench/commit/ea65bc1b24e1efc38cde861575972b4d9f050335) | `7055e1c75b326ce28c59df6b4837cbad037bcc593edc9f7e2e6ae3c425aee3ae` |
| [Rollback ZIP](https://github.com/zariouh/drivebench/actions/runs/49273747912/artifacts/16744630413) | [d43dfeb3b31ffed667c3c4879102368da583613f](https://github.com/zariouh/drivebench/commit/d43dfeb3b31ffed667c3c4879102368da583613f) | `d14f9f301945633cc36441e1086e601b50e3478e1bb6471593fe97c4a04860f3` |

Receiver 0.3.59-preview and Transport 0.3.30 retain Host 0.3.35, Core 0.3.16 and the bundled .NET 10.0.14 runtime. ReadyToRun applies to the Receiver only. Receiver tiering is off. Host tiering is on with Quick JIT for loops disabled. Android 0.3.71 stays installed. No APK was built. The rollback ZIP is the original 0.3.58 package from [its build](https://github.com/zariouh/drivebench/actions/runs/49172842260), checked against its previous digest.

## What changed

- **Phone management** — eeda397, 44bd861, b9514bb and ea65bc1. One application-owned store holds the Windows user-protected identity and exclusive file lease. Each listener borrows that store. Authentication and edits share the session gate. A change to trust or a new authenticated connection invalidates a pending confirmation, even after a quick disconnect. Disk writes run off the dispatcher. Bulk removal flushes the protected replacement and commits it before updating memory, refreshing the cards and announcing success. No schema or identity rotation is needed.
- **Controller** — 029a2d0 and b9514bb. Window load starts the neutral Host independently. The existing controller gate, output slot, recovery budget, neutral barrier, fresh input and activation checks remain authoritative. Losing a network retires its listener. Explicit Stop releases the Host and listener, with local management still available. Settings or relaunch can resume operation.
- **Networking** — 8f89bc0 and b9514bb. Every launch prepares the chosen transport. The optional transport preference falls back to the previous connection, then Wi-Fi / LAN. A single verified tether can offer scoped IPv6 and IPv4. Known adapter affinity, authorization, firewall boundaries and real ambiguity checks still apply. The adapter or permission decision continues preparation. Pairing invitations remain explicit.
- **Verification** — d159e9b, a4ea6c6 and ea65bc1. [Full candidate diff](https://github.com/zariouh/drivebench/compare/d43dfeb3b31ffed667c3c4879102368da583613f...ea65bc1b24e1efc38cde861575972b4d9f050335).

### Why the old cleanup could appear to do nothing

The previous review required the live listener and its last authenticated ID. Replacing the listener during confirmation could return without an explanation. A concurrent connection or changed protected identity could also reject the edit. The screenshots show ten pages and the management restriction. They do not establish which path occurred or whether a write failed on that PC.

After a fresh launch, no phone is assumed to be the current one. Select all marks entries **for removal**. Uncheck each phone to keep. If identical names make this unsafe, connect the intended phone once and disconnect it in the same running application. Review protects that authenticated ID across subsequent listener changes. Individual Forget and Forget all remain deliberate revocation actions. Revoking a credential requires new pairing for that credential, even after rollback.

## Evidence

- [Windows functional checks](https://github.com/zariouh/drivebench/actions/runs/49273747912/job/151598398308) cover preferences, adapter selection, USB, LAN authorization, reconnect, persistent trust, retirement, activation, posture, allocation contracts, feedback, IPC and diagnostics. The runner reported zero private sharing interfaces. Its physical Mobile Hotspot behavior remains unknown.
- [Native WPF and package checks](https://github.com/zariouh/drivebench/actions/runs/49273747912/job/151598398838) verified the 434-file archive, normal and direct launches, LAN QR generation, cancellation and regeneration, the four-second toast, controller startup failure and retry, and a rebind with one dry-run Host. WPF controls exercised cancellation, a blocked file replacement and a connection during confirmation. Each preserved 20 records. The successful path removed 19 from page ten, showed one card with no pagination and the correct success toast. The reopened protected store rejected all 19 removed proofs and accepted the retained one. The retained phone completed saved TLS reconnect. Offline rename, individual Forget after Stop and Forget all also passed.
- [Startup and edit matrix](https://github.com/zariouh/drivebench/actions/runs/49274309573/job/151600348397) used verification-only commit cafba3a, with the same production code and the downloaded Host. The normal window load path honored remembered USB with no tether, started a neutral dry-run Host without a listener and retained it across loopback rebind. Store-level rename, individual, selected and all-phone revocation were checked against disk during failed Host launch, automatic offline startup, listener startup, idle listening, rebind, Stop and after Stop. This test deliberately held lifecycle gates for deterministic overlap. The separate WPF dialog checks cover user input.
- [Actual packaged cleanup and rollback](https://github.com/zariouh/drivebench/actions/runs/49273747912/job/151600288758) used both downloaded ZIPs, the normal DriveBench.exe launchers, Windows UI Automation and a fresh hosted Windows profile with 20 synthetic protected records. The Receiver restored USB with no tether. Automation selected all 20, unchecked one, confirmed both dialogs, checked “19 saved phones removed” and inspected the file after shutdown. Launches in order 0.3.59 → 0.3.58 → 0.3.59 each showed the retained phone without pagination. All three subsequent disk checks found exactly that one record.

## Performance boundaries

[Matched Windows checks](https://github.com/zariouh/drivebench/actions/runs/49273747912/job/151600288813) run A1 (0.3.58), B (0.3.59), A2 (0.3.58) in separate processes on one runner. The shared WPF fixture loads each package’s Receiver, Transport and Core assemblies with .NET 10.0.14 and the packaged Host. It uses real authenticated loopback, OutputSlot, native IPC and compact diagnostics. An in-process synthetic phone and dry-run output replace Android and ViGEm. The startup metric measures window construction through Show. It excludes the native launcher, real adapter enumeration, user trust loading and the driver. Offline settlement includes starting the new Host in B. Preparation measures listener setup from the offline state and includes starting the Host in A.

Each phase has 1.5 seconds of settling. Resource samples span roughly six seconds offline, six listening and 25 active. CPU is process time. Managed bytes include the synthetic phone during driving and exclude the separate Host. Short windows have coarse CPU resolution. The compact histograms include setup and settling as defined by each metric. Fresh means a new armed sequence. IPC covers frame selection to Host read completion. Movement covers eligibility to selection. Times here cannot predict physical gameplay.

### First comparison

| Leg | Show / offline settled / prepare from offline (ms) | Active offer (Hz) |
|---|---|---|
| A1 | 814 / 814 / 397 | 120 |
| B | 476 / 748 / 106 | 120.02 |
| A2 | 443 / 444 / 336 | 120 |

| Leg | Phase | Seconds | Receiver bytes | Receiver CPU ms | Host CPU ms | Combined CPU (% of one core) |
|---|---|---|---|---|---|---|
| A1 | offline | 6.001 | 936 | 0 | 0 | 0.00 |
| A1 | listening | 6.011 | 30,728 | 31.25 | 46.88 | 1.30 |
| A1 | active | 25 | 1,961,848 | 578.12 | 0 | 2.31 |
| B | offline | 6.01 | 29,520 | 15.62 | 31.25 | 0.78 |
| B | listening | 6 | 32,272 | 62.5 | 0 | 1.04 |
| B | active | 25.012 | 1,974,184 | 2515.62 | 328.12 | 11.37 |
| A2 | offline | 6.001 | 936 | 15.62 | 0 | 0.26 |
| A2 | listening | 6.011 | 31,256 | 78.12 | 46.88 | 2.08 |
| A2 | active | 25.009 | 1,972,648 | 1531.25 | 171.88 | 6.81 |

Histogram percentiles are exclusive upper bounds in microseconds from the recorded bins. The maximum is the actual recorded value in microseconds.

| Leg | Interval | Samples | p50 / p95 / p99 / p99.9 below | Max | At least 10 ms | Below 100 µs |
|---|---|---|---|---|---|---|
| A1 | IPC | 3183 | 100 / 100 / 100 / 100 | 87 | 0 (0.000%) | 100.00% |
| A1 | Fresh | 3182 | 10000 / 10000 / 10000 / 10000 | 11472 | 1 (0.031%) | 0.00% |
| A1 | Movement | 3183 | 100 / 100 / 100 / 100 | 981 | 0 (0.000%) | 99.94% |
| A1 | Armed UDP | 3182 | 10000 / 10000 / 10000 / 10000 | 11492 | 1 (0.031%) | 0.00% |
| B | IPC | 3184 | 100 / 100 / 100 / 100 | 82 | 0 (0.000%) | 100.00% |
| B | Fresh | 3183 | 10000 / 10000 / 10000 / 10000 | 9008 | 0 (0.000%) | 0.00% |
| B | Movement | 3184 | 100 / 100 / 100 / 100 | 262 | 0 (0.000%) | 99.97% |
| B | Armed UDP | 3183 | 10000 / 10000 / 10000 / 10000 | 9016 | 0 (0.000%) | 0.00% |
| A2 | IPC | 3184 | 100 / 100 / 100 / 100 | 78 | 0 (0.000%) | 100.00% |
| A2 | Fresh | 3183 | 10000 / 10000 / 10000 / 10000 | 9139 | 0 (0.000%) | 0.00% |
| A2 | Movement | 3184 | 100 / 100 / 100 / 250 | 363 | 0 (0.000%) | 99.87% |
| A2 | Armed UDP | 3183 | 10000 / 10000 / 10000 / 10000 | 9168 | 0 (0.000%) | 0.00% |

Offline B used about 4.9 kB/s of managed allocations in the WPF fixture and 0.78% of one logical CPU across the two processes. The baseline left its controller off. B began Host work after Show and used 272 ms to reach neutral in this sample. Preparing the listener from there took 106 ms, compared with 397 and 336 ms for the old combined startup. These phases have different responsibilities. One cold window sample per leg cannot establish launch acceleration.

Fresh intervals and IPC showed no obvious deterioration in this short sample. The higher active CPU time of B warranted a second comparison. Windows reported 0 ms for A1 Host despite 3,183 reads. A zero reading here cannot mean zero execution. The unchanged baseline also varied considerably between A1 and A2.

### Reversed comparison

[Second Windows runner](https://github.com/zariouh/drivebench/actions/runs/49275025782/job/151602833208) used verification-only commit 1df76cf. Both downloaded packages were verified against the same digests. The order was candidate B1, original A and candidate B2. The fixture also queried Windows QueryProcessCycleTime at sample boundaries. Cycle counts include kernel and user execution and vary with processor implementation and frequency. Compare within the run only. They cannot be converted to wall time using an assumed processor frequency.

| Leg | Show / offline settled / prepare from offline (ms) | Active offer (Hz) |
|---|---|---|
| B1 | 887 / 1271 / 120 | 120.02 |
| A | 463 / 464 / 328 | 120 |
| B2 | 450 / 780 / 102 | 119.99 |

| Leg | Phase | Seconds | Receiver bytes | Receiver CPU ms | Host CPU ms | Combined CPU (% of one core) |
|---|---|---|---|---|---|---|
| B1 | offline | 6.011 | 29,448 | 62.5 | 31.25 | 1.56 |
| B1 | listening | 6.014 | 29,976 | 78.12 | 0 | 1.30 |
| B1 | active | 25.013 | 1,996,416 | 687.5 | 15.62 | 2.81 |
| A | offline | 5.999 | 936 | 0 | 0 | 0.00 |
| A | listening | 6.009 | 31,120 | 31.25 | 31.25 | 1.04 |
| A | active | 25.001 | 1,990,416 | 2687.5 | 281.25 | 11.87 |
| B2 | offline | 6.007 | 29,976 | 46.88 | 46.88 | 1.56 |
| B2 | listening | 6.014 | 30,728 | 125 | 0 | 2.08 |
| B2 | active | 25.011 | 1,979,800 | 1640.62 | 234.38 | 7.50 |

Histogram percentiles are exclusive upper bounds in microseconds from the recorded bins. The maximum is the actual recorded value in microseconds.

| Leg | Interval | Samples | p50 / p95 / p99 / p99.9 below | Max | At least 10 ms | Below 100 µs |
|---|---|---|---|---|---|---|
| B1 | IPC | 3183 | 100 / 100 / 100 / 100 | 89 | 0 (0.000%) | 100.00% |
| B1 | Fresh | 3182 | 10000 / 10000 / 10000 / 10000 | 10067 | 1 (0.031%) | 0.00% |
| B1 | Movement | 3183 | 100 / 100 / 100 / 100 | 287 | 0 (0.000%) | 99.94% |
| B1 | Armed UDP | 3182 | 10000 / 10000 / 10000 / 10000 | 10054 | 1 (0.031%) | 0.00% |
| A | IPC | 3184 | 100 / 100 / 100 / 250 | 169 | 0 (0.000%) | 99.87% |
| A | Fresh | 3183 | 10000 / 10000 / 10000 / 10000 | 12681 | 3 (0.094%) | 0.00% |
| A | Movement | 3184 | 100 / 100 / 100 / 500 | 1385 | 0 (0.000%) | 99.81% |
| A | Armed UDP | 3183 | 10000 / 10000 / 10000 / 10000 | 12650 | 3 (0.094%) | 0.00% |
| B2 | IPC | 3184 | 100 / 100 / 100 / 250 | 974 | 0 (0.000%) | 99.65% |
| B2 | Fresh | 3183 | 10000 / 10000 / 10000 / 10000 | 11545 | 2 (0.063%) | 0.00% |
| B2 | Movement | 3184 | 100 / 100 / 100 / 500 | 986 | 0 (0.000%) | 99.65% |
| B2 | Armed UDP | 3183 | 10000 / 10000 / 10000 / 10000 | 9642 | 0 (0.000%) | 0.00% |

| Leg | Offline, million cycles Receiver / Host | Listening | Active |
|---|---|---|---|
| B1 | 110.9 / 53.0 | 208.8 / 11.2 | 3072.4 / 262.1 |
| A | 2.3 / 0.0 | 196.8 / 87.4 | 2938.9 / 256.3 |
| B2 | 102.9 / 90.0 | 207.9 / 12.1 | 3233.5 / 258.5 |

### Interpretation

- **Confirmed offline cost in this fixture.** B held one neutral dry-run Host. Across the two orders the offline samples used 0.78–1.56% of one logical CPU across the two processes, with 29,448–29,976 managed bytes in the WPF process per six seconds. A had no offline Host, 0–0.26% and 936 bytes. Offline B resembled an idle listening session. No driver or real network enumeration was included.
- **Inconclusive active CPU cost.** Combined process CPU time was higher for B in the first comparison and lower for both B legs in reverse order. Cycle counts in reverse order were about 4% and 9% higher for B than the single A leg. That comparison includes the synthetic phone. It cannot establish a consistent product CPU regression or CPU parity. The Host recorded cycles even where CPU time read zero. Active managed bytes across all six 25-second samples ranged from 1.96 to 2.00 MB.
- **No demonstrated change in driving latency.** Across the two short comparisons, the synthetic sender offered 119.99–120.02 Hz. Three of 9,548 candidate fresh intervals reached 10 ms compared with four of 9,548 baseline intervals. Candidate maximum IPC transit was 974 µs versus 169 µs for the baseline. Candidate maximum movement selection was 986 µs versus 1,385 µs. The long IPC sample should remain visible. The experiment neither localizes that event nor establishes a repeatable improvement or regression. No inference about driver behavior or physical latency follows.
- **Build notes.** Windows compilation reported an existing constant-branch warning in compact timing export. The package workflow also warned about legacy GitHub action runtime declarations. All four candidate jobs and both supplemental Windows jobs completed successfully. The pre-existing synthetic 64-bit rollover case was outside these suites. No sequence logic was changed.


## Physical acceptance and rollback

1. Start with the chosen network unavailable. Open the extracted candidate once. With a working ViGEmBus driver check for one neutral Xbox controller and verified readback. Open Saved phones without connecting a phone. Avoid deleting any credential whose owner is uncertain.
2. Restore Wi-Fi or enable tethering for the selected transport. Allow a network if prompted. Reconnect from Android 0.3.71, check neutral activation and disconnect. On network loss verify neutral output and recovery with one Host. Confirm that Stop prevents a network change from restarting the Receiver, then reopen it.
3. If cleaning up duplicate entries, keep the protected phone or explicitly uncheck the phones to retain. Check the removal count and relaunch. To roll back, close the candidate and open the separate 0.3.58 folder under the same Windows account. Keep current trust data. Restoring an older database could restore revoked credentials.

For this build the root README supersedes older manual USB recovery wording in the bundled getting-started guide. Leave Direct USB selected while the cable returns. Android lists the saved PC by its discovered transport. An older Receiver may use the last successfully bound transport if a newer preference was saved before a network became available.

Physical USB, no-internet Wi-Fi, DHCP changes, Windows Mobile Hotspot, camera QR scanning, actual Android timing and ViGEm/XInput behavior still require devices. The results establish software behavior on Windows runners and do not resolve earlier physical latency outliers. No change to main or publication was made.
