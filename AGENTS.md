# DriveBench project guidance

## Task scope and engineering requirements

- Use the branch, baseline and scope authorized for the current task. Check the worktree and source revision before editing, and verify the actual tag and package when release identity matters. Ask when a material scope or product-policy decision requires authorization the user has yet to give.
- Before a behavior change, trace the affected workflow through its owners, callers and lifecycle. Read the source, relevant specification and tests, then preserve existing capabilities and verify the changed path. Match the depth of planning, review and testing to the risk.
- Work autonomously within authorization. Delegate to subagents only when the user explicitly asks. Keep one-off task instructions and status in the task or its handoff.

## Product invariants

- Connecting expresses intent to drive. Activation requires readiness and genuine current neutral and freshness proof. Keep activation automatic and exclude manual Stop/Resume controls and a Start driving step. Disconnect and Stop Receiver remain available as connection and listener actions. The Android cockpit Pause icon sends negotiated Xbox Start/Menu (`0x0010`). Games own their bindings.
- The Receiver owns network admission and the Host owns virtual controller output. Keep physical input, admission, submission and observed Windows output distinct. Keep fault classification independent of presentation and recording. Report unavailable readback separately from a confirmed mismatch. Controller verification describes Windows output. Game bindings and movement-to-screen latency require their own evidence.
- Preserve authenticated USB and local-network transports, certificate pinning, saved trust and one-phone ownership. Never silently switch transport, adapter or network. Revalidate the remembered binding before automatic preparation and respect an explicit Receiver stop. Disconnect retains trust. Forgetting trust and renewing the PC identity are separate explicit actions. Identity renewal requires disconnection and fresh enrollment.
- Preserve timing and safety policies unless the user authorizes a change. The current reference uses 60, 120 (default), 240 or 500 Hz input, a 40 ms packet-age limit, 200 ms source hold, 150 ms Host watchdog, 6 ms ordinary movement spacing (3.2 ms at 240 Hz and 1.6 ms at 500 Hz with negotiated hints), approximately 40 ms output probes, 25 ms ordinary status feedback, a 25 ms paused-neutral feedback lane and a nominal 72 ms Start/Menu pulse. Confirm the relevant values and semantics in source before any timing work.

## Established architecture and experience

- Normal Windows use starts at the portable `DriveBench.exe`. Retain separate Receiver and Host processes, dedicated native movement IPC and Receiver feedback, Receiver-only tiering suppression, default Host tiering with upfront `OutputLoop.Run` optimization, and high-resolution movement waits with managed fallback. Keep the status mailbox, worker checkpoints, XInput verification, neutral barriers and bounded recovery. Confirm previous Host exit before replacement and both native UDP workers' retirement before reporting shutdown complete. Keep these production defaults independent of optional recording. See [Windows architecture](docs/WINDOWS-ARCHITECTURE.md).
- Preserve the native, status-first WPF Receiver and the ability to reach setup, pairing, diagnostics and secondary actions. Display phone, controller and verification states independently. Check controls shows current Windows readback when available and identifies unavailable observations. Minimize or throttle visual work independently of operational recovery. Preserve saved settings, arbitrary portable extraction paths and graceful recording and shutdown.
- Keep Android out of Windows-only work. Home, app switching, screen-off and Activity recreation retain the connection and release interactive input when appropriate. Returning to the cockpit requires fresh readiness and proof. Recents removal retires the session and Wi-Fi request while retaining saved pairing. The connection-scoped Wi-Fi low-latency request is a framework request. Measure any radio effect separately. Preserve the existing signing identity, secure storage, touch and gyro behavior. See [Android lifecycle](android/README.md) and the [wire protocol](WIFI_PROTOCOL.md).

## Skills

Choose only the methods that help the task. For significant work, combine complementary skills where useful. Keep simple changes simple, challenge your own work against the actual requirements, and use checklists to record evidence. DriveBench requirements and the user's authorized scope govern.

| Skill | Use when |
| --- | --- |
| `sound-decisions` | An important choice calls for weighing evidence and trade-offs. |
| `software-engineering` | Implementing or debugging behavior where contracts, ownership or lifecycle matter. |
| `performance-engineering` | Measuring timing, resources or scheduling, or investigating a suspected regression. |
| `product-design` | Designing or materially refining an interaction, workflow or visual system. |
| `verification-delivery` | Reviewing changes critically, verifying acceptance, or delivering an authorized build. |

The [skill evaluation cases](docs/skill-evaluation/CASES.md) and [runbook](docs/skill-evaluation/RUNBOOK.md) are plans for controlled comparisons.

## Verification and delivery

- Verify the changed behavior at the relevant boundary. Use actual native rendering for material Windows visual changes and exercise recovery and shutdown when affected. Report source review, fixtures, CI, packaged execution and physical hardware as separate evidence. Prefer matched workloads, comparable exposure and targeted recordings over broad tracing. State limitations and preserve relevant evidence.
- Commit, push, build or publish only within the user's authorization. **Merging into `main` or promoting an isolated prerelease requires explicit user approval.** Follow the authorized branch, tag and workflow. Preserve prior releases and rollback paths.
- For an authorized normal Android release, ship one latency-enabled primary APK using the existing application and signing identity, with a matching Windows bundle when applicable. Keep keys in approved secret storage and reuse the pinned build cache where available. For Windows-only releases, use the existing Android package. Verify actual release contents, source identity and available digests, and provide accessible download links.

## Historical reference

[AGENTS-HISTORY.md](AGENTS-HISTORY.md) preserves the former root instructions and development records. [PROJECT_HANDOFF.md](PROJECT_HANDOFF.md) and earlier workstream documents provide historical evidence and version-specific context. Use the current task, this guidance and the actual source and release to determine which policies and versions apply.
