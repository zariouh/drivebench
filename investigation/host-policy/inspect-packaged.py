"""Inspect startup ETW for all packaged Host processes even when a verification assertion fails."""
import csv
import json
from pathlib import Path
import sys

for path in sorted(Path(sys.argv[1]).glob("packaged-*")):
    pids = [r["pid"] for r in csv.DictReader((path/"processes.csv").open(encoding="utf-8-sig"))
            if r["role"] == "host"]
    requested = int(next(line.split("=")[1] for line in (path/"ui-workload.txt").read_text().splitlines()
                         if line.startswith("activation_requested_qpc=")))
    kernel = (path/"scheduler-coverage.txt").read_text().strip()
    frequency = int(kernel.split()[0].split("=")[1])
    rows = list(csv.DictReader((path/"worker-jit.csv").open(encoding="utf-8-sig")))
    for pid in pids:
        events = [event for event in rows if event["pid"] == pid]
        reader = [e for e in events if e["method"] == "DriveBench.Host.HostFrameReader.ReadDedicated"]
        observed = {"pid":pid, "settings":[e["tier"] for e in events if e["event"]=="settings"],
                    "reader":[[e["event"],e["tier"]] for e in reader], "kernel":kernel,
                    "clr":(path/"jit-coverage.txt").read_text().strip(),
                    "background_jit_threads":len({e["tid"] for e in events if e["event"]=="background-start"})}
        if reader:
            tid = reader[0]["tid"]
            first = {e["method_id"]:e for e in events if e["tid"]==tid and e["event"]=="start"}
            costs = []
            for e in events:
                t = int(e["tick"])
                old = first.get(e["method_id"])
                if e["event"] == "load" and e["tid"] == tid and old is not None and t >= requested:
                    costs.append(((t-int(old["tick"]))*1e6/frequency,e["method"],e["tier"]))
            observed["reader_activation_top_us"] = sorted(costs,reverse=True)[:10]
        print(f"::notice title={path.name} Host {pid}::" + json.dumps(observed,separators=(",",":")))
