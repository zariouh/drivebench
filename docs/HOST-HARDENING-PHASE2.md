# Host hardening phase 2

Windows Receiver 0.3.37 and Host 0.3.29 use the existing Android 0.3.60-minimal app. The comparison win-x64 build is the first Host-hardening release (Receiver 0.3.36 and Host 0.3.28, commit `cc436d4403a4b2eae17d606515d685821b6874ae`). This package uses minimal diagnostics and the existing pairing data in the Windows profile.

## Choose an IPC mode

Launch **tools/Run-DriveBench-Application-Trace.cmd** from the extracted package. Pick **A** for the existing asynchronous IPC, **R** for a dedicated Host reader, **W** for a dedicated Receiver writer, or **B** for both. Normal **DriveBench.exe** launches use asynchronous IPC. The launcher sets the mode for its own processes only and records it in the Desktop directory name and compact CSV header.

Each dedicated direction uses a normal-priority dedicated thread, the existing same-user byte pipe, a private Windows overlapped event, and one outstanding read or write. The low event-handle bit suppresses completion-port delivery for these operations. An operation either completes inline or waits on its event and the cancellation event. On cancellation, the worker cancels its own outstanding request and drains it before releasing the buffer and pipe handle. Reader and writer reuse the existing frame decoder, mailbox, epoch and deadline logic. The output device still has one writer. Reverse feedback and supervision retain their existing execution model.

## Read the exceptional worker phases

The existing `HostGapAdmission` and `HostGapWait` records remain. Two additional lanes retain at most 128 exceptional rows each. Join lanes by Host instance, output epoch, report sequence, and final selection timestamp A. All timing fields are monotonic microseconds.

| Lane | A | B | C | D | E | F | G |
| --- | --- | --- | --- | --- | --- | --- | --- |
| HostGapPreviousWork | Final selection | Previous verification complete | Previous status-gate attempt | Previous status-gate acquired | Previous status gate released | Previous shared publication return | Previous compact-recording return |
| HostGapSelectionWork | Final selection | First iteration since previous report | Final iteration start | Final selection-gate attempt | Final selection-gate acquired | Revalidation-gate attempt | Revalidation-gate acquired |

A zero denotes unavailable or inapplicable. Publication return is absent when using reverse pipe status. These are sampled software boundaries. A long interval can include preemption as well as code, gate or backend time. The pending timestamp describes a chain of eligible unsubmitted movement, including superseded frames. It does not indicate when the last frame became eligible or when Windows ran the worker. A killed Host may lose unsaved records.

## Physical comparison and rollback

1. Keep Android 0.3.60-minimal and the same direct USB setup. Compare the first Host-hardening release against Phase 2 **A** to isolate the worker changes. Compare Phase 2 **A** against **B** to isolate IPC on the same build.
2. Close each Receiver before opening the next. Use the application-only launcher, the same game and settings, and similar active-driving durations. Start the Android latency recording after activation and stop it after gameplay.
3. Export on Android after stopping the test. Close Receiver to flush the Windows CSVs. Retain the Android CSV and each labeled Desktop `DriveBench-application-*` folder. The single-sided modes can help isolate a meaningful result from **B**.
4. To roll back, close Phase 2 and run DriveBench.exe from the original Host-hardening extraction. Saved pairing remains in the Windows profile.
