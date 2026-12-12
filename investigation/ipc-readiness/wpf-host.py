"""Check whether the unchanged published Host shows the ancillary reader JIT inventory."""
import csv
import json
from pathlib import Path
import sys

NAMES = ("OutputLoop+MovementAdmission.", "LatencyTrace.NoteHostRead", "LatencyTrace+Sample..ctor")
for root in map(Path, sys.argv[1:]):
    activation = next(int(line.split("=")[1]) for line in (root / "ui-workload.txt").read_text().splitlines()
                      if line.startswith("activation_requested_qpc="))
    freq = int((root / "scheduler-coverage.txt").read_text().split()[0].split("=")[1])
    readers = set()
    for file in root.glob("drivebench-latency-host-*.csv"):
        records = list(csv.reader(file.open(encoding="utf-8-sig", newline="")))
        pid = next(row[1] for row in records if row and row[0] == "process")
        readers.update((pid, row[2]) for row in records if row[:2] == ["worker", "ipc-reader"])
    jit = []
    for row in csv.DictReader((root / "worker-jit.csv").open(encoding="utf-8-sig", newline="")):
        if (row["pid"], row["tid"]) not in readers or row["event"] != "start":
            continue
        method = row["method"]
        if any(name in method for name in NAMES):
            jit.append({"pid": int(row["pid"]), "method": method,
                        "from_first_activation_request_us": (int(row["tick"]) - activation) * 1_000_000 // freq})
    print(f"::notice title={root.name} published Host reader JIT::" + json.dumps(jit, separators=(",", ":")))
