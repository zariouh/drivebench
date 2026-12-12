import csv
import json
from pathlib import Path
import sys

sys.path.insert(0, sys.argv[1])
from summarize import compact, histogram, WINDOWS

for folder in ('reference', 'candidate'):
    evidence = Path(sys.argv[2]) / folder
    data = {}
    for trace in evidence.glob("drivebench-latency-*.csv"):
        bounds, rows = compact(trace)
        metrics = {(row[1], int(row[2])): row[3:] for row in rows if row and row[0] == "metric"}
        for name in ("ipc", "host_read_process", "host_selection", "fresh_controller_interval", "feedback_send_interval"):
            stage, index, threshold = WINDOWS[name]
            if (stage, index) in metrics:
                data[name] = histogram(metrics[stage, index], bounds, threshold)
        for row in rows:
            if row[:2] == ["outlier", "IngressTotals"]:
                data["ingress"] = dict(zip(("received", "overflow", "invalid", "suspensions", "recoveries"), map(int, row[5:10])))
    if not data.get("ingress") or "ipc" not in data:
        raise RuntimeError(f"{folder}: missing native stage populations or receiver ingress totals")
    print(f"::notice title={folder} sustained compact stage coverage::" + json.dumps(data, separators=(",", ":")))
