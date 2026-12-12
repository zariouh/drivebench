"""Extract matched metrics already present in the exact-candidate replay artifacts."""
import csv
import json
import sys
from pathlib import Path

sys.path.insert(0, sys.argv[1])
from summarize import leg

root = Path(sys.argv[2])
for directory in ("baseline", "candidate", "baseline-repeat"):
    work = root / directory
    result = leg(work)
    fmt = lambda filename: (work / filename).open(encoding="utf-8-sig", newline="")
    selected = {}
    for name in ("host_read_process", "host_submit", "host_verify", "bridge_publication_to_write",
                 "bridge_write_call", "udp_ingress_gap", "ingress_queue_time", "receiver_gate",
                 "feedback_send_call", "feedback_deadline_lateness", "feedback_native_wait_overshoot"):
        selected[name] = result["windows"].get(name)
    print(f"::notice title={directory} IPC and feedback stage distributions::" + json.dumps(selected, separators=(",", ":")))

    frequency, start, stop = map(int, (work / "window.txt").read_text(encoding="utf-8-sig").strip().split(","))
    identities = {}
    for group in result["headers"].values():
        for record in group:
            if record[0] == "worker":
                identities[int(record[2])] = record[1]
    last = {}
    running_us = dict.fromkeys(identities.values(), 0)
    dispatches = dict.fromkeys(identities.values(), 0)
    pauses = {}
    gc_suspend = []
    with fmt("scheduler.csv") as stream:
        for row in csv.DictReader(stream):
            tick, tid, pid = (int(row[k]) for k in ("tick", "tid", "pid"))
            kind = row["kind"]
            if tid in identities and kind == "in":
                last[tid] = tick
                if start <= tick < stop:
                    dispatches[identities[tid]] += 1
            elif tid in identities and kind == "out" and tid in last:
                elapsed = min(stop, tick) - max(start, last.pop(tid))
                if elapsed > 0:
                    running_us[identities[tid]] += elapsed * 1_000_000 // frequency
            elif kind == "gc-suspend-start":
                pauses[pid] = tick
            elif kind == "gc-restart-stop" and pid in pauses:
                elapsed = min(stop, tick) - max(start, pauses.pop(pid))
                if elapsed > 0:
                    gc_suspend.append((pid, elapsed * 1_000_000 // frequency))
    summary = dict(scheduled_us=running_us, dispatches=dispatches, gc_suspensions_pid_us=gc_suspend, ingress=result["ingress"])
    print(f"::notice title={directory} scheduler and ingress::" + json.dumps(summary, separators=(",", ":")))
