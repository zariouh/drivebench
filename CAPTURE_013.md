# DriveBench capture companion 0.1.3

Keep Android 0.3.4 and Receiver 0.3.5 installed.

The latest photos show that 0.1.2 stopped before recording: Packet Monitor lists the leftover `DriveBench_10596_check_e...` filter. Long names were truncated in the native table, preventing the old exact-name ownership check and cleanup. This is our companion defect; these photos do not identify the cause of the driving pauses.

0.1.3 uses 19-character private names for both stages and rejects longer names before running native commands. It recognizes only the exact photographed sole legacy row (number 1, displayed name above, UDP 49173, no extra rows/columns). It checks that no PktMon trace is active, rechecks the same row, removes it, and verifies an empty list before normal preflight. All other existing or unknown filters remain untouched. Do not run another tool that changes Packet Monitor while this companion runs; the native inventory/removal commands are not atomic.

## Run

1. Close old capture windows. Extract `drivebench-network-capture-0.1.3.zip` into your existing Receiver 0.3.5 folder, replacing only the companion files. Open DriveBench.Capture.exe and approve administrator access. Verify version 0.1.3.
2. Keep the phone connected normally and press Enter. The companion automatically removes the specific leftover if it is still present and safe to remove.
3. Wait for **Recorder verified** and **RECORDING**. Then Resume on the phone if needed and drive. After the first pause, return to the capture window and press Enter. If WAITING persists, record 20 seconds instead.
4. Attach the new Desktop ZIP. If the recorder check fails, attach that ZIP; no driving run is needed.

## Validation and limits

37 compiled orchestration/format checks pass, including the photographed legacy table, active trace protection, foreign/changed filters, long-name rejection and both stages under a native name-truncation model. Windows x64 publish and package checks pass. Native execution of 0.1.3 on the user's PC remains pending. This repairs the capture companion; it does not claim to fix the driving pauses.

The 5-second passive recorder check, positive timestamped packet requirement, 512MB disk ceiling per stage, NIC-only UDP 49173 scope, raw ETL retention and Enter/5-minute main stop remain. No network traffic, heartbeats, driver changes, Wi-Fi settings or application threshold changes. NIC timestamps are not over-air timestamps; virtual/physical appearances can duplicate packets. Prior zero-packet export remains a recording limitation to investigate if it recurs.
