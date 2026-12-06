# Receiver redesign capability audit

Baseline `55bfd90d933fc7165a508f0858db575b69496b87`. Visual reference `design/receiver-ui-proposal-v1` at `00a15c0`. The original precise-wait release is the rollback package.

| Capability | Baseline owner and entry | Preconditions and effects | Design location | Regression evidence |
|---|---|---|---|---|
| Start / stop / close | MainWindow.OnStart, StopNetworkAsync, OnClosing; RemoteReceiver; HostConnection | Bind eligible address, acquire trust lease and verified output. Close releases input, drains native UDP and retires Host. Baseline stops via Close. | Setup and Settings, native window close | Packaged startup, receiver-lifecycle, host-retirement, udp-retirement |
| Adapter discovery / USB selection | ReceiverAdapter.Enumerate; UsbReceiverBinding; WatchUsb | Current eligible address and strict scoped USB. Manual retry after cable change. | Contextual setup and Settings | USB suite and preference selection checks |
| Controller initialization / retry | MainWindow.ReplaceController; RecoveryPolicy; HostConnection | Output gate, retire old owner, install new owner and wait for neutral acknowledgement. Recovery polling currently occurs on the UI timer. | Status and Help | Fault ordering, reconnect-lifecycle |
| Pair invitation, QR, copy, expiry | RemoteReceiver.OpenPairing; MainWindow.MakeQr, OnCopy | Running listener, valid identity, no active session. Token is single-use and time-limited. Baseline has no explicit cancellation. | Contextual invitation panel | Authenticated network and invite-cancellation regression |
| Saved reconnect and automatic activation | RemoteReceiver, TrustedDeviceStore, Admission | Pinned authenticated peer and saved credentials. Arm requires genuine neutral proof and ready output. | Connection status | Persistent-trust, separate authenticated Host, Start/Menu |
| Disconnect | RemoteReceiver.DisconnectPhone | Ends session and releases output, retains trust and listener. | Connection footer | Live reconnect regression |
| Forget and renew | TrustedDeviceStore under RemoteReceiver gate | Disconnected only. Forget revokes trust, renewal replaces certificate and rebuilds Wi-Fi advertisement. | Settings, Saved phones | Persistent-trust and renewal checks |
| Connection and verification | RemoteReceiver.View, OutputSlot.Availability, HostConnection.Readback, shared HostStatus | Separate transport, permission and observed XInput status. | Two status rows, Check controls and Help | Presenter scenarios and status-delivery |
| Export and compact recording | MainWindow.OnExportDiagnostics, LatencyTrace, App.OnStartup, Host Program, trace tool | Full journal exists only on builds that enable it. Compact capture is startup-scoped and flushes at exit. | Help & diagnostics | Packaged recording and shutdown |
| Minimize, focus, cleanup | WPF native chrome, MainWindow timer and OnClosing | Minimize keeps transport and recovery alive. Native close waits for resource cleanup. | Native window and predictable secondary navigation | WPF viewport and keyboard scenarios, packaged cleanup |

The verification column lists intended checks. Results are recorded separately after execution.
