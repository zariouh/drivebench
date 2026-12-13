"""Join retained timing records to measured GC pauses without inferring attribution."""
import csv
import json
import sys
from collections import Counter
from pathlib import Path

root = Path(sys.argv[1])
for leg in ("A1", "B", "A2"):
    folder = root / leg
    trace = json.loads((folder / "analysis.json").read_text())
    frequency, start, stop = map(int, (folder / "window.txt").read_text().split(","))
    origin_us = start * 1_000_000 // frequency
    active_us = (stop - start) * 1_000_000 // frequency

    outliers = []
    for group in trace["diagnostics_tails"].values():
        for row in group:
            _, kind, session, sequence, pipe, *fields = row
            a, b, c, d, e, f, g, flags = map(int, fields)
            if kind == "Receiver":
                bounds = (a - f if f else a, e)
            elif kind == "Bridge":
                bounds = (d or b, c)
            elif kind == "HostRead":
                bounds = (b or a, c or a)
            elif kind == "HostCompleted":
                bounds = (c - max(f, g), c) if max(f, g) > 0 else (a, c)
            elif kind == "HostGapAdmission":
                bounds = (max(b, e), a)
            elif kind == "FeedbackSent":
                bounds = (a, c)
            elif kind == "HostMovementWait":
                bounds = (b, c)
            else:
                continue
            if 0 < bounds[0] <= bounds[1]:
                outliers.append((kind, int(sequence), bounds[0] - origin_us, bounds[1] - origin_us))

    scheduler = []
    with (folder / "near-gc-scheduler.csv").open(newline="", encoding="utf-8-sig") as stream:
        scheduler = list(csv.DictReader(stream))
    for event in scheduler:
        event["relative_us"] = (int(event["tick"]) - start) * 1_000_000 // frequency

    result = []
    for pause in trace["suspensions"]:
        begin, end = pause["start_us"], pause["restart_us"]
        if begin >= active_us or end < 0:
            continue
        joined = [item for item in outliers if item[2] <= end and item[3] >= begin]
        counts = Counter(event["worker"] + "/" + event["kind"] for event in scheduler
                         if begin <= event["relative_us"] <= end)
        result.append({"pause": pause, "overlaps_by_stage": Counter(item[0] for item in joined),
                       "overlap_examples": joined[:6], "dispatch_or_ready_during_envelope": counts})
    print(f"::notice title={leg} GC and retained latency correlations::" +
          json.dumps({"active_pauses": len(result), "total_retained_outliers": len(outliers),
                      "joined": result}, separators=(",", ":")))
