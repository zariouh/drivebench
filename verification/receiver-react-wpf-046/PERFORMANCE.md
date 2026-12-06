# Matched Windows measurements

Source `a88dc4a961336ae59f455c9cdf1a9876b8b77b59`. Reference `babfb4baf0a1090148765f4ce07ed7f8c626e9a3`. The same CI run supplies the candidate ZIP, native captures, packaged tests and measurements. All timing experiments here use authenticated synthetic input, native Windows named pipes and the dry-run controller backend.

[Exact-source workflow](https://github.com/zariouh/drivebench/actions/runs/47689851928) · [Authenticated comparison](https://github.com/zariouh/drivebench/actions/runs/47689851928/job/146211433868) · [Live WPF workload](https://github.com/zariouh/drivebench/actions/runs/47689851928/job/146211433926) · [Live metrics and Receiver traces](https://github.com/zariouh/drivebench/tree/evidence/receiver-active-ui-47689851928/verification/receiver-active-ui) · [Packaged startup and idle observations](https://github.com/zariouh/drivebench/tree/evidence/receiver-ui-packaged-47689851928/verification/packaged-ui)

## Transport and Host

The same Windows runner alternated the published baseline and candidate. Each package completed two 60-second trials and one 300-second trial with compact recording, plus a 30-second trial with recording disabled. The headless comparison loads the package's Windows transport components and launches its packaged Host. It isolates the execution pipeline from WPF rendering.

| Fresh Host update intervals | 0.3.45 | 0.3.46 |
| --- | ---: | ---: |
| Intervals across recorded trials | 25,231 | 25,242 |
| Median and P95 histogram range | 15–20 ms | 15–20 ms |
| P99 histogram range, by trial | 15–20, 25–30, 15–20 ms | 15–20 ms in all three |
| Intervals ≥20 ms | 112 (4.44 per 1,000) | 4 (0.16 per 1,000) |
| Intervals ≥50 ms | 0 | 0 |
| Longest observed interval | 29.654 ms | 33.013 ms |
| Armed admission age rejections / recorded ingress overflows | 0 / 0 | 0 / 0 |

One baseline repetition accounted for 110 of its 112 gaps ≥20 ms. These runs demonstrate that the candidate maintained the expected output interval under the tested workload. The short, variable tail counts cannot establish a timing improvement. These intervals measure successive updates.

## Native WPF with active input

Two trials per version ran in alternating order. Both versions spent about 12 seconds each visibly active, minimized, previewing, and navigating or changing theme. Both spent about six seconds inspecting the connection while driving. The candidate additionally spent six seconds resizing because the published baseline has fixed geometry. The test verified automatic activation, continued authenticated movement, controlled Host replacement after previous exit during minimize and a modal dialog, then close with Host retirement.

| Sample or range across repeated trials | 0.3.45 | 0.3.46 |
| --- | ---: | ---: |
| Authenticated input accepted in each timed phase | All offered sequences | All offered sequences |
| Visible active layout updates per 12 s | 1 | 1 |
| Minimized layout updates per 12 s | 0 | 0 |
| Active WPF process working set | 102.0–102.1 MiB | 117.1–117.9 MiB |
| Active process CPU per 12 s | 0–15.6 ms | 0–46.9 ms |
| Active Receiver managed allocations per 12 s | 1.30–1.31 MiB | 1.35–1.37 MiB |
| Active WPF handles and threads | 791–798 / 30–32 | 814–818 / 32–33 |
| Receiver queue maximum across live UI captures | 6.087 ms | 6.669 ms |
| Receiver acceptance-to-IPC-write maximum | 2.793 ms | 2.712 ms |
| Feedback generation-to-send ≥20 ms | 9/1,810 (4.97 per 1,000) | 23/2,008 (11.45 per 1,000) |
| Maximum unexpected feedback send-deadline lateness | 30.196 ms | 15.581 ms |

The feedback generation-to-send tail was higher in these two candidate runs. This metric includes pacing. Generation-to-worker stayed below 2.3 ms in both versions, and the candidate recorded zero send-deadline delays ≥20 ms versus one in the baseline. The WPF captures aggregate driving, UI interactions and recovery boundaries. They do not isolate which interaction contributed to feedback pacing. No accepted-input loss or observed liveness failure accompanied the difference.

The resource trade-off is visible. With repeated theme changes, the candidate processed 13 layout updates and allocated about 38.5 MiB per 12 seconds. The baseline processed nine updates and allocated about 12.2 MiB. This is a stress path, and the UI continues processing input during it. The candidate preview stress fixture repeatedly switches between its injected observed values and the dry-run backend's unavailable observation. It generated 198 layout updates and consumed 766–1,016 ms of CPU over 12 seconds. The baseline drew an unavailable preview and used 0–47 ms. This is an intentionally different rendering workload. Continuous live ViGEm preview cost remains a physical check. The synthetic phone executes in the WPF fixture process, and short CPU intervals are quantized by the host timer.

## Actual extracted portable startup

The test started both release ZIPs through their root launcher in a path with spaces and Unicode. After 12 seconds of settling, both showed 0 ms of measurable Receiver CPU over the next 25 seconds. The reference sampled 89.2 MiB, 496 handles and 16 threads. The candidate sampled 99.1 MiB, 517 handles and 17 threads. The candidate passed in-app recording start and stop restarts, remembered adapter preparation and explicit listener stop. The packaged runtime and the SDK-hosted WPF fixture runtime are independently identified in their records.

Windows architecture checks also exercised a native one-shot wake, timer creation and arming failures, cancellation, early new input, late deadlines and handle retirement. The UDP suite passed 600 retirements across IPv4 and IPv6, including confirmation that both workers retired. The portable CLR tests verified effective optimized Receiver JIT with clean and stale experimental startup settings. A deliberately imposed process-external CLR override still resulted in QuickJitted events when launched directly, consistent with the established override limitation.

Overall, the measured results support the isolated prerelease. The new visual tree uses more memory, and deliberately heavy UI activity uses more CPU. Fresh-update performance and operational recovery held within the tested conditions. Physical USB gameplay, real-output preview activity, GPU behavior and Windows assistive technology need separate verification.
