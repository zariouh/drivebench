"""DB-11. Analyze one complete Receiver/Host pair, on one Windows monotonic clock."""
import argparse
import csv
import math
from collections import Counter, defaultdict, namedtuple
from pathlib import Path
from statistics import median

from report import PcRow, Send, clock_range, read_trace

Row = namedtuple("Row", "session seq pipe a b c d e f g flags")


def load(path, role):
    rows, policy, coverage = [], None, None
    with path.open(encoding="utf-8", newline="") as stream:
        reader = csv.reader(stream)
        if next(reader) != ["drivebench-latency-minimal-v1", role]:
            raise ValueError(f"Expected {role} compact CSV")
        for tag, *v in reader:
            if tag == "db11-policy":
                policy = tuple(v)
            elif tag == "db11-coverage":
                coverage = tuple(map(int, v))
            elif tag == "db11-cpu":
                cpu, wall = map(int, v)
                print(role, "process CPU ms, elapsed ms", cpu / 1000, wall / 1000)
            elif tag == "db11":
                stage, session, seq, pipe, *fields = v
                rows.append((stage, Row(int(session), int(seq), pipe, *map(int, fields))))
            elif tag == "category" and v[0] == "SafetyEvent":
                print(role, "safety category/count", *v[1:])
    if not policy or coverage != (len(rows), len(rows)):
        raise ValueError(f"{role} missing or truncated DB11 capture {coverage}. Shorten run.")
    return policy, rows


def changes(rows, counts):
    # Only attribute a step across consecutive accepted armed packets of one epoch.
    # A repeated state can carry its first application after mailbox replacement.
    origins, accepted = {}, set()
    previous = phone = origin = None
    for stage, r in rows:
        if stage == "Phone":
            phone = r
        elif stage == "IngressTotals":
            print("received/overflow/invalid/suspensions/recoveries", *r[3:8])
        elif stage == "Receiver":
            key = r.session, r.seq
            if phone is None or phone[:2] != key:
                raise ValueError("Missing phone evidence")
            if not r.flags & 1:
                counts["rejected"] += 1
            if (r.flags & 5) != 5:
                previous = origin = None
                continue
            accepted.add(key)
            if not previous or previous.session != r.session or previous.flags != phone.flags or previous.seq + 1 != r.seq:
                counts["unattributed baseline or discontinuity"] += 1
                origin = None
            elif phone[7:10] != previous[7:10]:
                counts["analog changes"] += 1
                origin = phone, r, phone.e != previous.e
            else:
                counts["unchanged analog"] += 1
            if origin:
                origins[key] = origin
            previous = phone
    return origins, accepted


def analyze(receiver, host, sends=None, sequence=None):
    metrics, counts = defaultdict(list), Counter()
    origins, accepted = changes(receiver, counts)
    bridge = {(r.pipe, r.a): r for stage, r in receiver if stage == "Bridge"}
    reads = {(r.pipe, r.seq): r for stage, r in host if stage == "HostRead" and r.flags & 1}
    if not bridge.keys() & reads.keys():
        raise ValueError("No matching pipe and sequence")
    counts["accepted armed"] = len(accepted)
    counts["unbridged"] = len(accepted - {r[:2] for r in bridge.values()})
    counts["missing accepted Host read"] = len(bridge.keys() - reads.keys())
    applied, seen = set(), set()
    prev_seq = prev_time = state = verified = last_submit = None
    for stage, r in host:
        key = r.pipe, r.seq
        if sequence == r.seq:
            print(stage, r)
        if stage == "HostMovementWait":
            metrics["intended wait"].append(r.b - r.a)
            metrics["actual wait (including interrupted)"].append(r.c - r.a)
            if (r.flags & 3) in (2, 3):
                metrics["timed wake overshoot"].append(max(0, r.c - r.b))
        elif stage == "HostSubmit":
            state = r
        elif stage == "HostCompleted":
            if not state or state[1:4] != r[1:4]:
                raise ValueError("Unpaired submission")
            match = r.flags >> 8 == 5  # VerificationKind.Match
            counts[f"verification kind {r.flags >> 8}"] += 1
            if (r.flags & 15) != 1:
                prev_time = prev_seq = verified = last_submit = None
                continue
            if last_submit is not None:
                metrics["armed submit spacing"].append(r.a - last_submit)
            last_submit = r.a
            counts["armed submissions"] += 1
            metrics["submission bracket"].append(r.b - r.a)
            metrics["selection to submit"].append(r.a - r.d)
            if state.b:
                metrics["XInput observation bracket"].append(r.c - state.b)
            prior, verified = verified, state[5:8] if match else None
            if not r.seq or prev_seq == key:
                continue
            if prev_time is not None:
                metrics["fresh gap"].append(r.c - prev_time)
                if sequence == r.seq:
                    print("fresh gap us", r.c - prev_time)
            prev_seq, prev_time = key, r.c
            counts["fresh completions"] += 1
            applied.add(key)
            if key not in bridge or key not in reads:
                counts["unlinked completions"] += 1
                continue
            b, read = bridge[key], reads[key]
            if sequence == r.seq:
                print("bridge", b, "origin", origins.get(b[:2]))
            if b.d:
                metrics["admission to write"].append(b.b - b.d)
            metrics["IPC write duration"].append(b.c - b.b)
            metrics["IPC write start to read"].append(read.a - b.b)
            metrics["Host read to selection"].append(r.d - read.a)
            if b[:2] not in origins:
                continue
            phone, rx, steering = origins[b[:2]]
            if phone[:2] in seen:
                continue
            seen.add(phone[:2])
            if not match or prior is None or verified == prior or verified != phone[7:10]:
                counts["unverified or unchanged first output"] += 1
                continue
            counts["verified changes"] += 1
            metrics["first receive to XInput"].append(r.c - rx.a)
            metrics["first admission to XInput"].append(r.c - rx.e)
            metrics["snapshot to packet stamp"].append(phone.a - phone.b)
            metrics["receive to admission (changes)"].append(rx.e - rx.a)
            starts = {"snapshot": phone.b, "packet stamp": phone.a}
            if steering and phone.d:
                starts["gyro source"] = phone.d
            elif not phone.d and phone.c < phone.b:
                starts["touch source"] = phone.c
            send = (sends or {}).get(phone[:2])
            if send and send.armed and send.produced == phone.b and 0 < send.send <= send.submitted:
                starts["socket call"] = send.send
                if 0 < send.published <= send.send:
                    starts["publication"] = send.published
            for label, stamp in starts.items():
                # Android backdates touch by (event age in ms + 1) ms.
                # Bound with snapshot time instead of treating it as an exact event.
                latest = phone.b if label == "touch source" else stamp
                bounds = clock_range(r.c, stamp, latest, PcRow(*rx[3:]))
                if bounds:
                    for side, value in zip(("lower", "upper"), bounds):
                        metrics[f"{label} to XInput {side}"].append(value)
                else:
                    counts["missing clock bounds " + label] += 1
    counts["changes without linked output"] = counts["analog changes"] - len(seen)
    counts["accepted reads without fresh completion"] = len(reads.keys() - applied)
    return metrics, counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("receiver", type=Path)
    parser.add_argument("host", type=Path)
    parser.add_argument("--sequence", type=int)
    parser.add_argument("--android", type=Path, help="Optional detailed v1 trace")
    args = parser.parse_args()
    policy, receiver = load(args.receiver, "receiver")
    other, host = load(args.host, "host")
    if policy != other:
        raise ValueError("Mixed policies")
    print(*policy)
    sends = {}
    if args.android:
        kind, rows, coverage = read_trace(args.android)
        if kind != "android":
            raise ValueError("Expected Android trace")
        print("Android coverage", coverage)
        for row in rows:
            if row[0] == "send":
                sends[int(row[1]), int(row[2])] = Send(*map(int, row[3:]))
    metrics, counts = analyze(receiver, host, sends, args.sequence)
    print(dict(counts))
    gaps = metrics["fresh gap"]
    for ms in (5, 10, 20):
        print(f"fresh gaps >{ms} ms", sum(x > ms * 1000 for x in gaps), "/", len(gaps))
    intervals = metrics["armed submit spacing"]
    if sum(intervals):
        print("armed submissions/s", round(len(intervals) * 1e6 / sum(intervals), 2))
    if sum(gaps):
        print("fresh Hz within armed spans", round(len(gaps) * 1e6 / sum(gaps), 2))
    print("metric | n | median P95 P99 max (ms)")
    for name, data in sorted(metrics.items()):
        if data:
            data.sort()
            values = [median(data), *(data[math.ceil(len(data)*q)-1] for q in (.95, .99, 1))]
            print(name, len(data), *(f"{v/1000:.3f}" for v in values))


if __name__ == "__main__":
    main()
