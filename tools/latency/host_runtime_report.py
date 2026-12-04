"""Join a long-run Host compact export to its optional engineering EventPipe trace."""
import csv
import sys
from pathlib import Path


def report(folder: Path) -> str:
    host = list(csv.reader(next(folder.glob("drivebench-latency-host-*.csv")).open()))
    with (folder / "workload.csv").open() as source:
        workload = next(csv.DictReader(source))
    start = int(workload["start_us"])
    stop = int(workload["stop_us"])
    events_path = folder / "runtime-events.csv"
    events = []
    if events_path.exists():
        with events_path.open() as source:
            events = list(csv.DictReader(source))
    result = [f"{folder.name}: " + ",".join(f"{key}={value}" for key, value in workload.items())]
    for row in host:
        if row[0] in {"build", "ipc_mode", "host_runtime", "host_worker_start", "process"}:
            result.append(",".join(row))
    coverage_path = folder / "runtime-coverage.txt"
    if coverage_path.exists():
        result.append(coverage_path.read_text())
    bounds = next(row[1:] for row in host if row[0] == "histogram_upper_bounds_exclusive_us")
    for stage, metric in (("HostRead", "0"), ("HostCompleted", "0"), ("HostCompleted", "1")):
        row = next((r for r in host if r[:3] == ["metric", stage, metric]), None)
        if row:
            bins = list(map(int, row[4:]))
            count = sum(bins)
            cumulative = 0
            quantile = "unavailable"
            for i, value in enumerate(bins):
                cumulative += value
                if cumulative * 100 >= count * 99:
                    quantile = f"{bounds[i-1] if i else 0}..{bounds[i]}"
                    break
            result.append(f"{stage}.{metric} samples={count} p99_us={quantile} max_us={row[3]}")
    armed = next((r for r in host if r[:2] == ["coverage", "HostCompleted"]), [])
    armed_at = int(armed[11]) if armed else start
    result.append(f"HostCompleted coverage={','.join(armed[2:])}")
    spans = []
    suspend = None
    for event in events:
        stamp = int(event["qpc_us"])
        if event["event"] in {"tiered-settings", "tiered-rundown"}:
            result.append(f"{event['event']}={event['tier']}")
        if event["method"] == "DriveBench.Host.OutputLoop.Run":
            result.append(f"{event['event']} OutputLoop.Run tier={event['tier']} at_s={(stamp-start)/1e6:.3f} tid={event['thread']}")
        if event["event"] == "suspend-start":
            suspend = stamp
        elif event["event"] == "restart-complete" and suspend is not None:
            spans.append((suspend, stamp))
            suspend = None
    result.append(f"GC recorded suspend-to-restart max_us={max((b-a for a,b in spans), default=0)}")
    waits = {":".join((r[2], r[3], r[5])): r for r in host if r[:2] == ["outlier", "HostGapWait"]}
    gaps = []
    for r in host:
        if r[:2] != ["outlier", "HostGapAdmission"] or not start <= int(r[5]) <= stop:
            continue
        selected, preceding, eligible = int(r[5]), int(r[6]), int(r[9])
        wait = waits.get(":".join((r[2], r[3], r[5])))
        if not wait or not eligible:
            continue
        finished = int(wait[9])
        overlapping = [e["event"] + ":" + e["method"] for e in events
                       if preceding <= int(e["qpc_us"]) <= finished and e["method"]]
        gc = any(a <= finished and b >= preceding for a, b in spans)
        gaps.append((finished - preceding, f"frame={r[3]} armed_s={(finished-armed_at)/1e6:.3f} "
                     f"completion_gap_us={finished-preceding} pending_to_selection_us={selected-eligible} "
                     f"wake_to_selection_us={selected-int(wait[8]) if int(wait[8]) else 0} "
                     f"jit_events={','.join(overlapping[:6]) or 'none'} gc_overlap={gc}"))
    result.append(f"exceptional gaps selecting eligible movement={len(gaps)}")
    result.extend(row for _, row in sorted(gaps, reverse=True)[:8])
    wakes = []
    for r in host:
        if r[:2] != ["outlier", "HostGapPostWake"] or not start <= int(r[5]) <= stop:
            continue
        last_wait, next_iteration = int(r[6]), int(r[10])
        if not last_wait or next_iteration <= last_wait:
            continue
        jit = [e["event"] + ":" + e["tier"] for e in events if last_wait <= int(e["qpc_us"]) <= next_iteration
               and e["method"] == "DriveBench.Host.OutputLoop.Run"]
        wakes.append((next_iteration - last_wait, f"frame={r[3]} post_wake_us={next_iteration-last_wait} "
                      f"loop_iteration={r[11]} iterations_after_wait={r[12]} run_jit_overlap={','.join(jit) or 'none'}"))
    result.extend(row for _, row in sorted(wakes, reverse=True)[:5])
    return "\n".join(result)


if __name__ == "__main__":
    print(report(Path(sys.argv[1])))
