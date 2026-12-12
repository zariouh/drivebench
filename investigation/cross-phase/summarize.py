"""Summarize one bounded replay. Compact Windows percentiles are bucket intervals."""
import argparse
import csv
import json
import math
from pathlib import Path

PERCENTILES = (0.5, 0.95, 0.99, 0.999)
WINDOWS = {
    "fresh_controller_interval": ("HostCompleted", 1, 10_000),
    "host_selection": ("HostCompleted", 4, 1_000),
    "host_submit": ("HostCompleted", 2, 1_000),
    "host_verify": ("HostCompleted", 3, 1_000),
    "host_wait": ("HostMovementWait", 0, 1_000),
    "ipc": ("HostRead", 0, 100),
    "host_read_process": ("HostRead", 1, 1_000),
    "bridge_publication_to_write": ("Bridge", 0, 1_000),
    "bridge_write_call": ("Bridge", 1, 1_000),
    "udp_ingress_gap": ("Receiver", 0, 10_000),
    "ingress_queue_time": ("Receiver", 1, 1_000),
    "receiver_gate": ("Receiver", 2, 1_000),
    "receiver_decode": ("Receiver", 3, 1_000),
    "receiver_admission": ("Receiver", 4, 1_000),
    "feedback_send_interval": ("FeedbackSent", 0, 30_000),
    "feedback_admission_to_attempt": ("FeedbackSent", 1, 20_000),
    "feedback_send_call": ("FeedbackSent", 2, 1_000),
    "feedback_deadline_lateness": ("FeedbackScheduler", 2, 1_000),
    "feedback_native_wait_overshoot": ("FeedbackDeadlineWait", 0, 1_000),
}

def histogram(metric, bounds, threshold):
    maximum, *counts = map(int, metric)
    n = sum(counts)
    percentiles = {}
    for q in PERCENTILES:
        total = 0
        for i, count in enumerate(counts):
            total += count
            if total >= math.ceil(n * q):
                percentiles[str(q)] = [bounds[i-1] if i else 0, bounds[i] if i < len(bounds) else None]
                break
    past = sum(counts[bounds.index(threshold) + 1:]) if threshold in bounds else None
    return {"n": n, "quantile_bins_us": percentiles, "maximum_us": maximum,
            "threshold_us": threshold, "at_or_above": past,
            "at_or_above_pct": None if past is None else 100 * past / n}

def exact(values, threshold):
    samples = sorted(values)
    n = len(samples)
    if not n:
        return {"n": 0}
    count = sum(v >= threshold for v in samples)
    return {"n": n, "quantiles_us": {str(q): samples[math.ceil(q*n)-1] for q in PERCENTILES},
            "maximum_us": samples[-1], "threshold_us": threshold, "at_or_above": count,
            "at_or_above_pct": 100 * count / n}

def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as file:
        return [{k: int(v) for k, v in d.items()} for d in csv.DictReader(file)]

def gaps(rows, field):
    return [b[field] - a[field] for a, b in zip(rows, rows[1:])]

def compact(path):
    with path.open(encoding="utf-8-sig", newline="") as file:
        data = list(csv.reader(file))
    bounds = next([int(v) for v in row[1:-1]] for row in data if row and row[0] == "histogram_upper_bounds_exclusive_us")
    return bounds, data

def leg(path):
    named = {}
    tails = {}
    found = {}
    header = {}
    for file in sorted(path.glob("drivebench-latency-*.csv")):
        bounds, table = compact(file)
        kind = table[0][1]
        header[kind] = [row for row in table if row and row[0] in {
            "build","ipc_mode","execution_profile","feedback_cadence","host_runtime","host_movement_wait","process","worker"}]
        if kind in found:
            raise ValueError(f"Ambiguous compact file for {kind}: {path}")
        found[kind] = ([row for row in table if row and row[0] in {"coverage","category","unavailable"}])
        tails[kind] = [row for row in table if row and row[0] == "outlier"]
        metrics = {(row[1], int(row[2])): row[3:] for row in table if row and row[0] == "metric"}
        for name, (stage, i, threshold) in WINDOWS.items():
            if (stage, i) in metrics:
                named[name] = histogram(metrics[stage, i], bounds, threshold)
    sender = [r for r in rows(path / "sender.csv") if r["armed"]]
    feedback = rows(path / "feedback.csv")
    publication = rows(path / "publication.csv")
    interval = sender[-1]["send_us"] - sender[0]["send_us"] if len(sender) > 1 else 0
    return {"peer_summary": (path / "peer.txt").read_text(encoding="utf-8-sig").strip(),
            "armed_send_hz": (len(sender) - 1) * 1e6 / interval if interval else None,
            "receiver_summary": (path / "server.txt").read_text(encoding="utf-8-sig").strip(),
            "ingress": (path / "ingress.txt").read_text(encoding="utf-8-sig").strip(),
            "windows": named, "coverage": found, "tails": tails, "headers": header,
            "jvm": {
                "sender_interval": exact(gaps(sender, "send_us"), 10_000),
                "sender_lateness": exact((max(0,r["awake_us"]-r["due_us"]) for r in sender), 1_000),
                "sender_before_socket": exact((r["send_us"]-r["plan_us"] for r in sender), 250),
                "sender_socket_call": exact((r["returned_us"]-r["send_us"] for r in sender), 250),
                "snapshot_age": exact((r["plan_us"]-r["snapshot_us"] for r in sender), 10_000),
                "sender_skipped_sequence_positions": sum(max(0,b["seq"]-a["seq"]-1) for a,b in zip(sender,sender[1:])),
                "feedback_arrival_interval": exact(gaps(feedback,"arrival_us"), 30_000),
                "feedback_decode_authenticate": exact((r["authenticated_us"]-r["arrival_us"] for r in feedback), 250),
                "feedback_coordinator": exact((r["processed_us"]-r["authenticated_us"] for r in feedback), 250),
                "feedback_total": exact((r["processed_us"]-r["arrival_us"] for r in feedback), 250),
                "publication_gap": exact(gaps(publication,"at_us"), 10_000),
                "publication_execution": exact((r["done_us"]-r["at_us"] for r in publication), 250),
                "publication_wake_lateness": exact((max(0,r["at_us"]-r["due_us"]) for r in publication), 1_000),
            }}

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("evidence", type=Path)
    args = parser.parse_args()
    print(json.dumps({p.name: leg(p) for p in sorted(args.evidence.iterdir()) if (p/"peer.txt").is_file()}, indent=2))
