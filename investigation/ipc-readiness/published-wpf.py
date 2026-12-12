"""Inventory JIT starts in the published WPF Receiver fixture's actual worker threads."""
import collections
import csv
import json
from pathlib import Path
import sys

directory = Path(sys.argv[1])
pids, tids = {}, {}
first_armed_us = []
for path in directory.glob("drivebench-latency-*.csv"):
    who = "receiver" if path.name.startswith("drivebench-latency-receiver-") else "host"
    with path.open(encoding="utf-8-sig", newline="") as f:
        for row in csv.reader(f):
            if row and row[0] == "worker":
                tids[row[2]] = row[1]
            elif row and row[0] == "process":
                pids[row[1]] = who
            elif row[:2] == ["coverage", "HostCompleted"] and int(row[11]):
                first_armed_us.append(int(row[11]))
starts = collections.Counter()
target = []
with (directory / "worker-jit.csv").open(encoding="utf-8-sig", newline="") as f:
    for row in csv.DictReader(f):
        method = row["method"]
        if row["event"] != "start":
            continue
        role = tids.get(row["tid"], pids[row["pid"]] + "-other")
        starts[role] += 1
        if pids[row["pid"]] == "receiver" and (
                method.endswith("MonoClock.Ticks") or method.endswith("Queue`1[System.UInt64].Dequeue") or
                method.endswith("Dictionary`2[System.UInt64|System.UInt64].Remove") or
                method.endswith("Dictionary`2[System.UInt64|System.UInt64].TryInsert")):
            target.append({"role": role, "method": method, "qpc_us": int(row["tick"]) // 10})
result = {"starts_by_role": starts, "target": target, "first_armed_qpc_us": sorted(first_armed_us),
          "kernel": (directory / "scheduler-coverage.txt").read_text().strip(),
          "jit": (directory / "jit-coverage.txt").read_text().strip()}
(directory / "published-wpf-jit.json").write_text(json.dumps(result, indent=2))
print("::notice title=Published WPF JIT::" + json.dumps(result, separators=(",", ":")))
assert first_armed_us, "published Receiver fixture never activated"
