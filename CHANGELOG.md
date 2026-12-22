# DriveBench changes

## 0.4.0 native experiment

- Branched from stable `98f4b3f`. The protocol oracle and supervised Receiver preceded the direct Rust Host and Windows checks at `2484658`. WPF remains the interface and the independent managed implementation remains available.
- Consolidated Host startup containment, recovery, verification diagnostics and preview freshness. Added repeated child-exit, retry, stale authority and control-frame boundary checks. See [native development notes](native/README.md) for evidence limits.
- No Android, protocol or product version change. No physical validation or release.

## 0.4.0 development baseline

Android, Windows Receiver and Controller Host share product version 0.4.0. Android version code 106 follows 105. Package IDs, signing inputs, protocol versions, negotiated capabilities and saved settings are unchanged.

- Retained the adaptive split Control Center, pairing scanner, Help & About, pedal guidance and fill options, Racing handbrake and vibration settings, Simulation button pages and Offline indicator.
- Kept the 500 Hz change-aware sender with an 800 µs maximum advance. Kept 60, 120 and 240 Hz pacing and the 120 Hz default.
- Made immediate latest-state selection and Windows native event signaling the single Windows driving policy. Kept pre-activation preparation, WPF resource reuse and minimized preview suspension, TLS buffer reuse and idle acknowledgement parsing.
- Removed experimental recorders, tracing services, capture helpers, timing exports, alternative policies and benchmark workflows. Preserved operational troubleshooting, completed-status publication and watchdog checkpoints.
- Replaced historical candidate pipelines with development checks. Packaging scripts retain the existing preview certificate check and Receiver-only ReadyToRun policy. No distribution is attached to this milestone.

Previous experiments found occasional long controller submissions and restoration pauses. Their underlying causes remain unresolved. No hardware validation or new performance claim applies to this cleanup.
