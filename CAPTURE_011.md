# DriveBench capture companion0.1.1 — Windows empty-list parsing correction

Keep Android0.3.4 and Receiver0.3.5. This updates only the capture companion.

## What happened

Both uploaded result ZIPs contain command/error/info logs and **no packet data**. On both attempts, `logman query -ets` succeeded and `pktmon filter list` succeeded, returning:

```text
Packet Filters:
    None
```

Companion0.1.0 recognized a different empty-list wording and incorrectly rejected this output. It stopped before adding filters or starting capture. The user's network settings and capture filters were left unchanged. These ZIPs do not establish anything new about the driving-pause cause.

The corrected parser accepts the observed header-plus-None form, while rejecting a bare None, extra filter rows and unknown extra output. Existing unrelated-capture/filter protection remains. It does not clear pre-existing filters to bypass the failure.

## Replace and run

1. Close the old capture window.
2. Extract all contents of `drivebench-network-capture-0.1.1.zip` into the existing Receiver0.3.5 folder, replacing the previous capture companion files. Leave the receiver/phone versions unchanged.
3. Open DriveBench.Capture.exe and approve administrator access. Verify its first line says **0.1.1**. With the phone connected, press Enter and wait for **RECORDING** before driving.
4. After the first phone pause, return to the capture window and press Enter. If Resume stays WAITING, record20seconds of that state instead.
5. Attach the new generated DriveBench-capture…ZIP from your Desktop.

The companion sends no packets and changes no controller deadlines, firewall or Wi-Fi settings. It records existing UDP49173 at NIC capture points,256byte prefixes, circular16MB, Enter/five-minute stop. It requires the existing receiver folder's runtime. See CAPTURE_010.md for unchanged capture format, ownership safeguards and interpretation limits.

## Verification

The old parser fails the regression using the observed Windows22621 listing retained in `testdata/pktmon-empty-windows-22621.txt`. The corrected version passes **19 compiled orchestration checks**, including a start/finish sequence fed that actual empty-list fixture and preservation of all previous foreign-filter/capture protections. Subsequent native outputs in that orchestration test are simulated, not a Windows run.

Windows x64 self-contained publish succeeds. Executable administrator manifest, existing runtime compatibility, ZIP CRC/digests and companion version are checked. Receiver/Host/Android source remains unchanged. No old application suites are rerun for this companion-only correction.

**Actual packet recording/export on the user's PC remains pending.** The logs confirm successful Windows preflight commands only; they contain no NIC trace. This is a fix for the companion's parser, not a claimed driving-pause fix.
