# DriveBench input latency capture

Use the matching Android APK and Windows bundle to record a full opt-in run. The report reader also accepts historical sidecars with shorter coverage.

## Record the next interruption

1. Close the old Receiver. Extract the Windows ZIP, then double-click **Record-DriveBench.cmd** on the gaming PC. It starts the normal Receiver with opt-in application tracing and launches the UDP capture companion. Approve the administrator prompt for the capture companion. Use your usual controller phone, hotspot phone, and gaming PC.
2. Start the Receiver. On Android, open **Control Center → Advanced & Diagnostics → Start latency capture**, close Control Center, then connect or reconnect as usual. Press **Enter** in the capture console once connected and wait for **RECORDING**. Drive normally for **8–10 minutes**, even if you notice an interruption early. Write down the approximate time and whether you felt the controls stop, saw a phone warning, or both. The capture stops at ten minutes or when you press **Enter**.
3. On Android, select **Stop latency capture** and **Export latency trace**. Under **Input and connection log**, copy the report or use **Export Diagnostics** if your build offers a ZIP. On the PC, use **Export Diagnostics** and save the Windows ZIP in the desktop `DriveBench-latency-…` folder shown by the launcher. Close the Receiver normally to flush its application CSVs.
4. Send the **Android CSV and connection log or Android diagnostics ZIP**, the **Windows capture ZIP**, and the **Windows latency folder** with its Receiver/Host CSVs and diagnostics ZIP. Include the desktop `DriveBench-receiver-timing.log` if present and your timing notes. Use a fresh Receiver launch and phone capture for each test.

If **Admission delay captured** appears, a short repeat with the [Windows scheduling profile](../../ADMISSION-DIAGNOSTICS.md#optional-short-windows-scheduling-trace) can distinguish a consumer that was ready but unscheduled from a thread still waiting or doing work. The extracted bundle includes the profile and `ADMISSION-DIAGNOSTICS.md`. Start the recording shortly before the repeat. Export diagnostics and stop WPR promptly after the delay to retain the kernel events. This is optional for the first run. Its memory trace is system-wide and can include process names.

With tracing enabled, each Windows process holds up to 196,608 timing records and checkpoints on a background worker every 30 seconds and at normal process exit. Android keeps up to 81,920 successful UDP submissions and 81,920 touch publication records, plus 163,840 gyro, feedback and warning records. At 60 Hz the fixed buffers leave room for a 10-minute drive and setup, with approximately 21 MiB of Android trace storage allocated only while capturing or awaiting export. Coverage footers show capacity and incomplete records. Start recording before the measured drive. A killed process can lose unflushed records. An Android export is required before restarting the app. Capture input and output rates and safety deadlines remain the same.

## Analyze a run

Copy the Android CSV into the trace folder. Run the report with Python 3.10 or newer from the extracted Windows package. Include files for each output host used in the same run.

```powershell
$traces = Get-ChildItem (Join-Path ([Environment]::GetFolderPath('Desktop')) 'DriveBench-Latency-01\*.csv')
python .\report.py $traces.FullName
```

It reports sample count, median, P95, P99, and maximum in milliseconds. P95 and P99 use the nearest rank. It gives two-minute gap and PacketAge windows relative to the first captured accepted armed input. Check that a window covers the intended part of the drive before comparing runs, especially when activation predates recording. An unmatched sequence can reflect capture coverage, loss, unauthenticated data, ingress overflow, or coalescing. Check the Receiver timing log for lifetime ingress overflow and invalid packet counts.

| Segment | Measured boundary |
| --- | --- |
| Touch callback to publication | The latest eligible control touch callback received by the cockpit and the UI-thread publication that first includes it. Other eligible callbacks coalesced before publication are counted. |
| Publication to UDP | The snapshot actually read by the sender, its source age, sender wake gap, encoding, socket call start, and successful return. The wake-gap distribution samples wakes that produce a captured send and uses the immediately preceding wake even when that wake sent no packet. |
| UDP to PC receipt | Android socket submission somewhere within the send call, then the return of the Windows application's socket read. |
| Receipt to acceptance | Socket read, bounded ingress queue, receiver lock wait, authentication/decoding, and the admission decision. Authenticated rejections are counted separately. |
| Acceptance to host | The existing mailbox and pipe writer, plus the host's completed frame read. The pipe write call and read can overlap. |
| Host to output | Host selection, submission call and completion after readback. Output lease-state and Start bit transitions, and repeats taking at least 5 ms, have separate rows. A dry-run backend has its own labels. |
| Return feedback | PC due and socket send times, phone receipt and authentication/processing. Join by session and feedback sequence, with the forward echo supplying clock bounds where available. The warning rows record the cockpit entering or leaving the feedback warning independently of control output. |
| Windows Packet Monitor | Timestamp at the Windows network interface capture point for the in-session UDP port, along with packet sequence from the header. This can distinguish earlier batching from Windows socket-reader delays. Captured Windows arrival cannot locate a particular wireless hop or all buffering before that capture point. |

UDP samples join on the existing session ID and packet sequence. The receiver adds a sidecar mapping to the existing host pipe instance and frame sequence. Touch reporting uses the first captured send and first backend submission carrying each touch publication. A lineage older than one second is omitted from touch-to-backend correlation. MotionEvent history, sensor-only input, and system-generated cancellations are outside the touch distribution. Snapshot timestamps mark the publication path immediately before the volatile store.

Android timestamps come from its elapsed realtime clock. Windows receiver and host use the same machine's Stopwatch counter. The analyzer estimates the relationship between devices using the existing authenticated four-timestamp clock exchanges and reports a lower and upper bound for each percentile. The model includes its existing timing cushion and drift allowance. The analyzer extends that allowance back to the Android stage. Invalid or inconsistent offsets are counted and omitted. No one-way path symmetry is assumed.

These are application boundaries. The first Android timestamp follows OS touch acquisition. Socket completion includes OS buffering and scheduling, with no separate radio or NIC measurement. The last boundary is return from the ViGEm submission API. Game polling, simulation, and display latency require other instrumentation.

Tracing is off by default. The enabled paths append to fixed-size buffers and do no file I/O on the control, socket, or output paths. Application sidecars contain timestamps and correlation IDs and omit axes, addresses, pairing credentials, and keys. The Windows diagnostics ZIP can include expected and observed virtual-controller state. Packet Monitor captures traffic for the DriveBench UDP port and includes network headers. Keep the capture scoped to the test and share only with your support recipient.

## Gyro and long-session audit

### Gyro source and verified behavior

Android prefers `TYPE_GAME_ROTATION_VECTOR` and falls back to `TYPE_ROTATION_VECTOR`. The requested period is 16,667 µs with zero requested batching. The sensor thread rejects malformed or out-of-order samples and posts one coalesced main-thread callback. The main input looper uses the latest sample and an existing 16 ms fallback. Touch maps eligible events on that looper directly. Gyro adds callback scheduling, the thread handoff, and a time-based filter. Both modes share the snapshot store, UDP cadence, Receiver admission, Host, and virtual-controller submission.

Center stores a normalized reference quaternion. Steering uses the relative twist about the device's screen normal, a 1.2° dead zone, configurable full-lock angle, and a 20 ms exponential time constant in Android 0.3.54 (25 ms in 0.3.52). Synthetic tests cover repeated Center, equivalent signs, wraps, pure cross-axis motion, singular poses, invalid and out-of-order callbacks, an eight-minute constant-angle hold, reversal, and return to neutral. The first nominal 16 ms step reaches 55.1% of the target compared with 47.3% previously. An ideal continuous exponential reaches 90% in 46.1 ms compared with 57.6 ms previously. These are filter-only results. Delivered sensor frequency, jitter, actual steering response, and drift are unmeasured. The requested response adjustment changed only the time constant. The neutral activation check uses the measured pose inside the existing dead zone.

A 180° landscape display reversal previously retained the old center and could treat the reversed grip as full steering. The gyro reference now carries that display rotation. A detected change releases controls on the existing session and requires a fresh Center. Same-display foreground return keeps the reference, clears transient motion, and waits for fresh data. Exact ±180° quaternion representations now agree at the wrap boundary. Failed Center attempts still clear calibration. Reconnection and deliberate mode changes still reset it. A fixed software reference cannot prevent the sensor estimate itself from drifting.

### Recorded interruption evidence

The November 29 Windows Npcap trace includes 24,318 consecutive input sequences from one reconnect, with 46.44 s of startup before the first armed packet and 371.49 s of armed Touch input. Assigning each capture gap to the later packet and requiring both neighboring packets to be armed gave these complete windows.

| Minutes from first armed packet | Armed input gaps | Gaps ≥50 ms | Gaps ≥50 ms/min | P99 gap | Maximum gap |
| --- | ---: | ---: | ---: | ---: | ---: |
| 0–2 | 6,943 | 31 | 15.5 | 29.7 ms | 132.8 ms |
| 2–4 | 7,024 | 30 | 15.0 | 29.2 ms | 117.5 ms |
| 4–6 | 7,031 | 29 | 14.5 | 28.5 ms | 115.8 ms |

The first ≥50 ms gap occurred 1.84 s after activation. Minutes 3–5 also contained 29 gaps. The final 11.49 s of coverage after minute 6 is a partial window. This run shows no late increase in capture gaps. It provides limited evidence about longer or Gyro sessions and about actual output interruption frequency.

All 26 matched Receiver socket gaps ≥50 ms already existed in capture, with a maximum discrepancy of 0.291 ms. The Android send CSV covers a separate earlier portion of the same run. At sequence 9,108 the capture gap was 132.77 ms, followed by seven packets in about 0.02 ms. Android sends remained 17–18 ms apart around that burst. The trace places those examples between phone socket submission and Windows capture. It cannot distinguish phone Wi-Fi, hotspot/wireless, or Windows adapter buffering. The Receiver ring contains only the last 6,511 admission decisions, including 76 packet-age rejections. The longest gap between accepted inputs in that tail was 114.35 ms. The timing log records one late transition to neutral recovery after the last input and then TLS termination. HUD warnings, capture gaps, rejected packets, output release, and a disconnected session are separate observations.

### Short physical follow-up

1. Follow the full-run procedure above for capture, admission, output and feedback in the same session. Note connection time and when controls first become usable. Mark any settings or export focus breaks so they can be excluded. Use the analyzer’s clock bounds for cross-device durations.
2. Repeat Touch and Gyro under comparable temperature, charging, display, network, and workload conditions. For Gyro, use a support and a repeatable angular mark. Center once, hold neutral and a slight turn, reverse, then return to the original pose. Record the angle and reported steering offset at the beginning and late in the run, then repeat after Home, screen-off, and reversing the landscape display. For short-trace comparison, Android CSV source-to-send age and Receiver/Host CSVs measure software stages. A local development build with `drivebenchFlightRecorder=true` also records accepted gyro callback timestamps and event age. It adds tracing load and is outside standard APK delivery.
3. Compare ≥50 ms gaps/minute, gap percentiles, burst sizes, stale-input and feedback excursions, and separately verified neutral output or disconnects for equal windows. If later windows repeatedly worsen, reconnect immediately while the phones and PC are still warm. A reset of the pattern would motivate a session-age investigation. Persistence would motivate checking device and network conditions. Nearby WLAN scan completions, GC counts, and temperature are clues to correlate with the first delayed stage.

## Start/Menu and the LFS keyboard

Use the matched Windows package. Compare the virtual controller's XInput state during several taps while holding a steady steering or pedal position. The expected digital mask is `0x0010` during the pulse and `0x0000` after it, with the same analog axes. The Host compares the complete button mask in its native readback. Its dry-run tests exercise the report but do not exercise ViGEm on a physical machine.

Reproduce the symptom in Live for Speed, note exactly which UI appears, and record the game's binding and any active Steam Input, overlay, or remapper. Compare one layer at a time in a controlled run if available. Retain the user's original settings and attribute the keyboard only after the raw input and the responsible layer are identified. The older Start implementation's code also used `Xbox360Button.Start` and `0x0010`. The keyboard report alone does not establish Guide input.

## Compare Android publication before and after

Use Android Preview 0.3.29 and 0.3.30 with the same Windows 0.3.10 receiver and unchanged phone, network, display settings, controller settings, and workload. Keep Touch and Gyro runs separate. Calibrate Gyro the same way before each run.

1. With the session armed, start Android latency capture from Control Center, close the panel, and run the same 20–30 second input sequence. Include motion, a stationary hold, and a release. Repeat at least three times per build and mode. Export each Android CSV under a distinct name.
2. From the extracted Windows package, run the same report on each Android CSV separately, for example `python .\report.py .\0.3.30-touch-01.csv`. Compare sample counts, median, P95, P99, and maximum for touch callback → publication, oldest input source age at UDP submission, and both sender wake and successful UDP submission gaps. Use the armed-only input-source row. Check coverage for buffer limits and compare the recorded windows if a trace filled.
3. Repeat the same runs with latency capture off for CPU measurements. On a PC with ADB connected, save a fixed 30-second process sample during each run. For example, in PowerShell:

   ```powershell
   $drivebenchPid = (adb shell pidof -s com.drivebench.controller.preview).Trim()
   adb shell top -b -d 1 -n 30 -p $drivebenchPid > cpu-0.3.30-touch-01.txt
   ```

   Record app CPU alongside sender gap distributions. Keep CPU sampling identical across versions.

Event-driven publication removes the wait for a UI timer after an eligible touch or a new gyro sample. The independent UDP cadence still limits when that snapshot can leave the phone. The trace counts touches coalesced before publication, so review that count and the per-send source age when interpreting touch distributions.

## Compare the Windows output loop

Use the same Android build, phone, Windows PC, game, and network for both receiver versions. Start with the 0.3.10 latency package and then use 0.3.11 from a separate extracted folder. Follow the capture steps above with a new trace directory for each 20–30 second run. Repeat the same movements, holds, release, and idle periods at least three times per version. Android capture is optional for this comparison because both relevant clocks are on the PC.

Run the 0.3.11 analyzer on each matching receiver/host CSV pair. Compare matched sample count, median, P95, P99, and maximum for PC input accepted → ViGEm submission, Host read → ViGEm call, and ViGEm call duration. Check coverage and status before comparing the runs. A missing frame may be deliberately coalesced, so a low latency statistic should be read alongside the matching counts.

After each run, save the desktop receiver timing log and `%LOCALAPPDATA%\DriveBench\host.log`. If the output watchdog fires, save the receiver timing log before restarting. The watchdog record includes the age of the last completed output, the age of the last advancing status received, how old that completion was on receipt, and the supervisor polling gap. The 150 ms supervision limit remains the same. Status timing can reveal late delivery, and the optional 0.3.11 host trace can distinguish backend call from readback time when the relevant records are present. A killed host may lose its last unflushed trace records.

The baseline ViGEm numbers are physical Windows measurements. The synthetic Linux scheduler comparison uses an in-memory backend and excludes the pipe, driver, and game.

## Compare the short Windows movement wait at 60 Hz

The Host 0.3.12 package contains Receiver 0.3.11 and a new host. Use this same package for both arms. It keeps the ordinary managed wait by default. Setting `DRIVEBENCH_PRECISE_OUTPUT_WAIT=1` before launching the receiver requests the Windows high-resolution one-shot timer. The host uses it only while a fresh frame is held by the existing 8 ms movement spacing limit. Windows 10 version 1803 or later is required for the timer. The ordinary timeout remains a fallback.

1. Use Android Preview 0.3.31 at **60 Hz (default)**, the same Wi-Fi and Windows PC, and the same game, track, steering mode, and input workload. Close any previous receiver before each run. From PowerShell in the extracted package, start a distinct trace folder for each run. Use `managed` and `precise` for the two modes and alternate their order across at least three pairs.

   ```powershell
   $mode = 'precise'  # Use 'managed' for the control run
   $run = '01'
   $desktop = [Environment]::GetFolderPath('Desktop')
   $traceDir = Join-Path $desktop "DriveBench-60Hz-$mode-$run"
   New-Item -ItemType Directory -Path $traceDir -ErrorAction Stop | Out-Null
   $env:DRIVEBENCH_LATENCY_TRACE_DIR = $traceDir
   Remove-Item Env:DRIVEBENCH_PRECISE_OUTPUT_WAIT -ErrorAction SilentlyContinue
   if ($mode -eq 'precise') { $env:DRIVEBENCH_PRECISE_OUTPUT_WAIT = '1' }
   Start-Process -FilePath .\DriveBench.Receiver.exe
   Remove-Item Env:DRIVEBENCH_LATENCY_TRACE_DIR
   Remove-Item Env:DRIVEBENCH_PRECISE_OUTPUT_WAIT -ErrorAction SilentlyContinue
   ```

2. Connect and Resume. Once the receiver is armed, drive for 5 seconds to settle. Start the phone's latency capture in **Control Center → Advanced & Diagnostics**, then close Control Center. For 30 seconds repeat the same sequence in each run. Use 10 seconds of steering and alternating pedals, 10 seconds of held throttle with steering, and 10 seconds of pedal releases and resumed motion. If any trace reached its cap, repeat that run with faster setup. Keep any deliberate interruption or Stop test in a separate run.
3. Stop and export the Android capture. Close the Windows receiver normally and copy the Android CSV into that run's trace folder. Save the desktop receiver timing log, the phone connection report, and `%LOCALAPPDATA%\DriveBench\host.log`. In the host log, verify the latest startup says `movement-wait=managed` or `movement-wait=precise` as intended. A `managed (precise unavailable)` startup is a fallback and cannot be used as a precise run.
4. In PowerShell, run the package's analyzer on the completed files.

   ```powershell
   $traces = Get-ChildItem (Join-Path $traceDir '*.csv')
   python .\report.py --target-hz 60 $traces.FullName
   ```

   Compare sample counts and median/P95/P99/max for acceptance → host read, host read → report selection, report selection → ViGEm submission, and acceptance → ViGEm submission. Compare the movement spacing remaining at read, eligible → selected, backend call, and readback/completion rows to distinguish timer delay from the serial backend. Eligibility is estimated from the completed host read, the previous backend completion, and the movement floor. The estimate also includes decode, host lock and scheduling effects. Check the precise timer wake count, coalesced/unmatched counts, source recoveries, and watchdog records alongside the distributions. A zero wake count means no precise wakes were observed in that trace. The ViGEm call includes report preparation and API return. It does not capture the game's polling or display.
5. Repeat the same 30-second workload with `DRIVEBENCH_LATENCY_TRACE_DIR` unset and the same managed/precise launch steps. Use the Windows process CPU commands in **Compare 60, 90, and 120 Hz**. Compare receiver and host CPU separately. Consider enabling precise mode by default only after matched runs show an improvement in the tail without a CPU, coalescing, or reliability regression.

The trace keeps the same v1 CSV format. Host 0.3.12 uses previously unused HostSubmit columns for report selection, the prior movement floor when applicable, the previous backend completion, and a cumulative count of precise timer wake signals. Flag bit 1 (value 2) indicates that a high-resolution timer was created. These fields do not establish which wake resumed any specific report.

## Compare 60, 90, and 120 Hz

Use Android Preview 0.3.31 and the same PC 0.3.11 receiver/host build for all three rates. In **Control Center → Advanced & Diagnostics → UDP transmission rate**, select **60 Hz (default)**, **90 Hz**, or **120 Hz** before starting the capture. The setting persists. A pending sender wait completes on its previous schedule, and the next wait uses the current selection. The session and sequence continue through the change.

1. Use the same phone, PC, network, controls, game, and workload. Capture matching 20–25 second runs at each rate with movement, a steady hold, and release. Keep Touch and Gyro results separate. Repeat each rate at least three times and rotate the order. Start fresh PC trace files each run. The higher rate fills the trace buffer sooner.
2. Save the Android trace, receiver trace, host trace, phone connection report, and desktop receiver timing log for each run. Compare the change in PC recoveries over the run. Keep any source expiry, age rejection, or watchdog events alongside the timings. Short gaps indicate packet spacing and do not by themselves establish the cause of a burst.
3. From the updated source ZIP, use `tools/latency/report.py` on the matching files, for example:

   ```powershell
   python .\report.py --target-hz 90 $traces.FullName
   ```

   Compare median, P95, P99, maximum, and sample counts for Android UDP submission gaps, wake gaps, armed input-source age, PC authenticated arrival gaps, and touch-to-first-ViGEm bounds. Also compare the counts of short gaps (under 75% of the target period), out-of-order arrivals, and reused armed snapshots. Arrival spacing variation is the absolute difference between the PC receive interval and Android submission interval for consecutive sequences seen at both ends. It does not subtract absolute phone and PC clocks.
4. Repeat with tracing off for CPU. Use the Android ADB procedure above with matching 30-second samples. On Windows, sample elapsed time and process CPU time with the following PowerShell commands while repeating the same workload. The result expresses use as a percentage of one logical core.

   ```powershell
   $before = @{}
   Get-Process -Name DriveBench.Receiver,DriveBench.Host | ForEach-Object { $before[$_.Id] = $_.CPU }
   $elapsed = [Diagnostics.Stopwatch]::StartNew()
   Start-Sleep -Seconds 30
   $elapsed.Stop()
   Get-Process -Id ([int[]]($before.Keys)) | ForEach-Object {
       '{0} {1:F2}% of one logical core' -f $_.ProcessName, (100 * ($_.CPU - $before[$_.Id]) / $elapsed.Elapsed.TotalSeconds)
   }
   ```

60 Hz keeps the original fixed delay after each send attempt. The experiments compensate for at most one eighth of a period of processing time, then wait from the completed attempt. Late slots are skipped. A faster sender can reduce the wait for a new publication and can reuse the same snapshot when the input producer is slower. Repeated packets keep the original source timestamp. Compare that reuse rate, latency tails, and recovery counts before considering a different default.

## December 2 full-path replay

Android 0.3.55, Receiver 0.3.32 and Host 0.3.25 identified the same source revision, `e7bf1898160531dce6bfc5e6fe1ffe954b1f1658`. Matching the capture and CSVs by session and sequence yielded 42,482 consecutive captured inputs. All 250 socket-read gaps of at least 50 ms already met that threshold at capture. The 239 with adjacent recorded Android sends had 16.927–18.155 ms between submissions. The whole armed session had 584 PacketAge rejections. Six full two-minute Receiver windows had 31, 22, 23, 115, 27 and 31 long gaps. Capture started later than the Receiver. This run supports a temporary increase in minutes 6–8.

| Feedback sequence | Forward capture gap (ms) | PC outbound feedback spacing (ms) | Phone return receipt spacing (ms) |
| --- | ---: | ---: | ---: |
| 4,128 | 146.980 | 62.212 | 153.703 |
| 5,033 | 125.472 | 57.978 | 180.174 |
| 12,161 | 123.294 | 63.009 | 167.868 |

Windows captured an outgoing status packet inside each forward stall. These are intervals within each clock domain. Capture records traffic at a Windows network interface; socket submission and outbound capture both precede actual wireless delivery. Android records no rendered feedback warning in its export. At sequence 10,000 the socket gap was 28.817 ms longer than the capture gap. Upstream batching and local scheduling can contribute to the same event.

The Android framework held the connection-scoped low-latency request, and Windows reported that its media-streaming request succeeded. Neither observation measures radio power state. Controller Wi-Fi queuing, wireless contention/retries, hotspot forwarding, and adapter or driver buffering remain candidates. Of 248 spacings between long armed capture gaps, 85 were between 2.7 and 3.5 seconds; only four of 249 long gaps were within one second of a recorded WLAN scan completion. Those timestamps describe completion and give no scan airtime. The evidence does not justify adjusting scan, power, buffer or pacing settings.

At 53.28 seconds, input 3,095 mapped to completed frame 3,011. Frames 3,012–3,015 reached the Host. Frame 3,016 still identified 3,011 as the last completion, 96.846 ms earlier. The maximum intervening socket spacing was 25.906 ms. The adjacent readback intervals were 24 and 28 µs. A latest-state mailbox permits replacement before submission. The recording cannot attribute the writer's lost time to a wait, preemption, runtime pause or lock. Across 43,194 new reports, median readback plus completion was 48 µs, maximum 1.499 ms. For input 41,650 the pipe write returned after 86.347 ms, while the Host read its frame 1.337 ms after the call began. That entire write duration cannot be charged to forward delivery of that frame.

With opt-in timing enabled, Host 0.3.26 records a `HostGap` row for each interval of at least 50 ms between actual completions, including repeats. A/B hold previous/current completion; C/D/E hold the final wait entry, requested deadline and return within that interval; F/G hold the final selection gate entry and sample. All are Windows monotonic microseconds. Flags record the WaitAny result (1 = input, 2 = precise timer, 258 = timeout, −1 = no wait). Zero wait timestamps mean there was no wait since the previous completion. Other waits may precede the recorded one. For a reproducible local pause, align this row with HostRead/HostSubmit and the Host PID, native worker TID from host.log and a short ReadyThread/context-switch trace using the bundled WPR profile. A long interval at a boundary can include time the worker was unscheduled.

### Smallest useful physical comparison

Keep the same controller phone on the same hotspot, with the same steering mode, workload, power state and display. If the hotspot supports concurrent USB tethering and local traffic between its clients, move **only the PC leg** to USB, select the USB adapter's private IPv4 in the Receiver, and verify pairing and bidirectional feedback before driving. Ensure the PC traffic actually uses USB. Record ten minutes with the existing launcher, then repeat on Wi-Fi under comparable warm conditions. This changes the PC radio leg and the hotspot's forwarding interface. A reproducible reduction implicates that changed portion; it does not identify an individual driver. If the tether interfaces are isolated, use PC Mobile hotspot if supported and select its local hotspot address. That comparison also changes the PC's role and removes the forwarding phone; historical symptoms occurred on both hotspot types.

Send the capture ZIP, both Windows latency CSVs, Windows diagnostics ZIP and timing log, Android latency CSV and diagnostics, topology, and approximate times of perceived interruptions for each run. At fresh Host startup, before moving anything, check for verified output and inspect neutral state in the Windows controller panel. If verification fails, include the startup section of `%LOCALAPPDATA%\DriveBench\host.log`, including driver file version and slot. Closing the Receiver window with a healthy phone connected should show the intentional-close message and permit saved-PC reconnect. A forced or unreachable peer can only produce the unknown-disconnect message.
