#!/usr/bin/env python3
"""Inspect matching DriveBench exports without comparing Android and Windows clocks."""
import argparse
from collections import Counter
import json
from zipfile import ZipFile


def load(path, component):
    with ZipFile(path) as z:
        manifest = json.loads(z.read("manifest.json"))
        if manifest["schema"] != 1 or manifest["component"] != component:
            raise ValueError(f"Expected schema 1 {component} diagnostics")
        events = [json.loads(line) for line in z.read("events.jsonl").splitlines() if line]
        summary = json.loads(z.read("timing-summary.json"))
    return events, summary


def key(row):
    return row["session"], row["feedback_seq"], row["input_seq"]


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("android_zip")
    p.add_argument("windows_zip")
    args = p.parse_args()
    phone, phone_summary = load(args.android_zip, "android")
    pc, pc_summary = load(args.windows_zip, "receiver")
    sent = {key(r): r for r in pc if r["kind"] == "FEEDBACK_SEND_END" and r["reason"] == "ACCEPTED"}
    arrivals = {key(r): r for r in phone if r["kind"] == "FEEDBACK_RECEIPT"}
    shared = set(sent) & set(arrivals)
    print(f"Exact session/feedback/echo joins: {len(shared)}")
    if not shared:
        print("No matching history in these main event windows. Check capture overlap and nested incident archives.")
        return 2
    phone_sessions = {k[0] for k in arrivals}
    print("PC feedback stages for overlapping sessions",
          dict(Counter(r["kind"] for r in pc if r["session"] in phone_sessions and r["kind"].startswith("FEEDBACK_"))))
    print("Android proof outcomes", dict(Counter(r["reason"] for r in phone if r["kind"] == "PROOF")))
    print("Android events unavailable in snapshot", phone_summary["unavailable"])
    print("Receiver events unavailable in snapshot", pc_summary["unavailable"])
    by_session = {}
    for k in shared:
        by_session.setdefault(k[0], []).append(k)
    gaps = []
    for session_keys in by_session.values():
        session_keys.sort(key=lambda k: int(k[1]))
        for a, b in zip(session_keys, session_keys[1:]):
            android_gap = arrivals[b]["time_us"] - arrivals[a]["time_us"]
            pc_gap = sent[b]["time_us"] - sent[a]["time_us"]
            gaps.append((android_gap, pc_gap, a, b))
    for phone_us, pc_us, a, b in sorted(gaps, reverse=True)[:5]:
        print(f"session {a[0]} feedback {a[1]}->{b[1]} Android receipt spacing {phone_us} us, PC submission spacing {pc_us} us")
    print("Only local intervals were subtracted. An unmatched send can reflect lost delivery, app receive timing, or incomplete capture.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
