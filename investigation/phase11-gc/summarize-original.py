"""Locate GC events in the recreated fixture's original measurement window."""
import json
from pathlib import Path
import sys

root = Path(sys.argv[1])
read = lambda name: (root / name).read_text(encoding="utf-8-sig")
workload = dict(cell.split("=", 1) for cell in read("workload.txt").strip().split())
coverage = json.loads(read("coverage.json"))
frequency = coverage["frequency"]
begin, end = (int(workload[k]) for k in ("start_us", "stop_us"))
assert coverage["first"] * 1_000_000 // frequency <= begin < end <= coverage["last"] * 1_000_000 // frequency
events = [json.loads(line) for line in read("gc-events.jsonl").splitlines()]

def timed(event):
    return event["tick"] * 1_000_000 // frequency - begin

bounds = []
for row in events:
    if row["kind"] in ("start", "stop", "suspend-start", "suspend-complete", "restart-start", "restart-complete"):
        bounds.append([timed(row), row["role"], row["kind"], row["fields"]])
answer = {"workload":workload,"coverage":coverage,"events":bounds}
print("::notice title=Recreated combined fixture GC::" + json.dumps(answer, separators=(",", ":")))
(root / "original-analysis.json").write_text(json.dumps(answer, indent=2))
