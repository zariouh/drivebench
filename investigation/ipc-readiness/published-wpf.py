"""Inventory JIT starts in the native WPF fixture with published ReadyToRun Receiver code."""
import collections
import csv
import json
from pathlib import Path
import sys

from targets import TARGET

directory, variant = Path(sys.argv[1]), sys.argv[2]
kernel = (directory / "scheduler-coverage.txt").read_text().strip()
frequency = int(kernel.split()[0].split("=")[1])
milestones = dict(line.split("=", 1) for line in (directory / "ui-workload.txt").read_text().splitlines()
                  if line.startswith("activation_"))
requested = int(milestones["activation_requested_qpc"])
observed = int(milestones["activation_observed_qpc"])
pids, tids = {}, {}
for path in directory.glob("drivebench-latency-*.csv"):
    who = "receiver" if path.name.startswith("drivebench-latency-receiver-") else "host"
    with path.open(encoding="utf-8-sig", newline="") as f:
        for row in csv.reader(f):
            if row and row[0] == "worker":
                tids[row[2]] = row[1]
            elif row and row[0] == "process":
                pids[row[1]] = who
starts = collections.Counter()
target = []
with (directory / "worker-jit.csv").open(encoding="utf-8-sig", newline="") as f:
    for row in csv.DictReader(f):
        method = row["method"]
        if row["event"] != "start":
            continue
        role = tids.get(row["tid"], pids[row["pid"]] + "-other")
        starts[role] += 1
        if pids[row["pid"]] == "receiver" and TARGET.search(method):
            target.append({"role": role, "tid": int(row["tid"]), "method": method,
                           "relative_to_activation_request_us": (int(row["tick"]) - requested) * 1_000_000 // frequency})
result = {"variant": variant, "starts_by_role": starts, "target": target,
          "activation_request_to_observed_us": (observed - requested) * 1_000_000 // frequency,
          "kernel": kernel, "jit": (directory / "jit-coverage.txt").read_text().strip()}
(directory / "published-wpf-jit.json").write_text(json.dumps(result, indent=2))
print("::notice title=Native WPF JIT inventory::" + json.dumps(result, separators=(",", ":")))
assert len({event["method"] for event in target}) == 4
assert all((event["relative_to_activation_request_us"] < 0) == (variant == "warmup") for event in target)
