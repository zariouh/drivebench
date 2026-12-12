import csv
import itertools
import json
from collections import defaultdict
from pathlib import Path
import sys

for profile in sorted(Path(sys.argv[1]).glob("wpf-*")):
    def rows(name):
        with (profile / f"{name}.csv").open(encoding="utf-8-sig", newline="") as handle:
            return list(csv.DictReader(handle))

    window = {r["phase"]: r for r in rows("windows")}
    resources = {(r["phase"], r["edge"]): r for r in rows("resources") if r["pid"] == window[r["phase"]]["receiver"]}
    scheduler = defaultdict(lambda: defaultdict(int))
    for row in rows("scheduler-summary"):
        if row["role"] != "receiver":
            continue
        for key in ("running_us", "dispatches", "ready_events"):
            scheduler[row["phase"]][key] += int(row[key])
    allocations = defaultdict(list)
    runtime_events = defaultdict(dict)
    for row in rows("clr"):
        if row["role"] != "receiver":
            continue
        metric = row["metric"]
        if metric.startswith("allocation-tick:"):
            allocations[row["phase"]].append((int(row["total"]), metric.split(":", 1)[1], int(row["count"])))
        else:
            runtime_events[row["phase"]][metric] = (int(row["count"]), int(row["total"]))

    report = {}
    hz = int((profile / "coverage.txt").read_text().split("frequency=")[1].split()[0])
    for phase, record in window.items():
        counters = resources.get((phase, "end"))
        elapsed = (int(record["end_qpc"]) - int(record["start_qpc"])) / hz
        reported = {"seconds": round(elapsed, 6), **scheduler[phase]}
        if counters:
            before = resources[(phase, "start")]
            reported.update({
                "process_cpu_ms": float(counters["cpu_ms"]) - float(before["cpu_ms"]),
                **{key: int(counters[key]) for key in ("working_bytes", "private_bytes", "handles", "threads")}
            })
        events = sorted(allocations[phase], reverse=True)
        reported.update(tick_count=sum(event[2] for event in events), sampled_interval_bytes=sum(event[0] for event in events),
                        major_sampled_types=[event[1] for event in events[:3]])
        report[phase] = reported
    # Split annotations to preserve all modes inside GitHub's per-step notice cap.
    for name, index in (("startup-shutdown", 0), ("steady-state", 1)):
        data = {key: value for key, value in report.items() if (key.startswith(("startup-", "shutdown-")) == (index == 0))}
        print(f"::notice title={profile.name} {name}::" + json.dumps(data, separators=(",", ":")))
    print(f"::notice title={profile.name} CLR contention and GC::" + json.dumps(runtime_events, separators=(",", ":")))
    with (profile / "allocation-stacks.csv").open(encoding="utf-8-sig") as handle:
        stacks = list(csv.DictReader(handle))
    resolved = [row for row in stacks if int(row["known_frames"]) > 0]
    calls = ((r["phase"], r["type"], r["stack"].split(" ← ")[0]) for r in resolved)
    print(f"::notice title={profile.name} WPF stack evidence::" + json.dumps({
        "coverage": (profile / "coverage.txt").read_text().strip(),
        "sampled_stacks": len(stacks), "resolved_stacks": len(resolved),
        "examples": list(itertools.islice(dict.fromkeys(calls), 12))
    }, separators=(",", ":")))
