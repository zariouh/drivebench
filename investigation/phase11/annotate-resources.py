"""Expose small, PID-filtered reports alongside the Windows CI artifacts."""
import csv
import json
from pathlib import Path
import sys

root = Path(sys.argv[1])
for name in ("windows", "resources", "clr", "scheduler-summary"):
    with (root / f"{name}.csv").open(encoding="utf-8-sig", newline="") as stream:
        rows = list(csv.DictReader(stream))
    for phase in sorted({row["phase"] for row in rows}):
        window = [row for row in rows if row["phase"] == phase]
        if name == "scheduler-summary":
            window = sorted(window, key=lambda row: -int(row["running_us"]))[:5]
        elif name == "clr":
            window = sorted(window, key=lambda row: -int(row["total"]))[:14]
        print(f"::notice title={root.name} {name} {phase}::" + json.dumps(window, separators=(",", ":")))
print(f"::notice title={root.name} ETW coverage::" + (root / "coverage.txt").read_text().strip())
