# DriveBench X360 adapter

Derived from [Casper's vigem-client 0.1.4](https://crates.io/crates/vigem-client/0.1.4), MIT. Keep license.txt with this source and include it in third-party notices. The upstream crate archive SHA-256 is `b857e6f99efe1e1eb1e4dfb035de8ae7ec8ec56bd1928edcbd7c6e4427634d52`. The local package is private and is pinned by the repository revision.

The Host uses only X360 enumeration, attachment, readiness, slot identification, update and unplug. Removed unrelated controllers, notifications, generic handle conversions, shared ownership traits, examples and unused helpers. Keep a single exclusive owner and a reusable event. All six requests share one checked immediate/pending completion path. Only the user-index call aliases its input and output buffer. A pending call owns the borrowed request through completion. Do not return early on timeout with a stack OVERLAPPED still outstanding.

Target and discovery events are fallible even in optimized builds. Attachment stops immediately on explicit access, handle, cancellation or device-loss failures. Other errors have a 32-serial search budget, independent of the four XInput slots. This conservative bound is a DriveBench policy and could exclude an installation with 32 occupied serials. The parent startup and progress limits remain authoritative even when an individual operation blocks. The Host requests explicit detach on normal retirement. Drop covers exceptional exits. Forced termination cannot prove driver cleanup.

Run the parent crate's driver_policy tests for the platform-independent decisions and compile the Windows target for ABI checks. Hardware-specific results require Windows with the supported bus. Re-evaluate these changes against upstream before updating or replacing this adapter.
