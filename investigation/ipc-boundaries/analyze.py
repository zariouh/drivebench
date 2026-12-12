"""Join bounded Receiver/Host observations on pipe identity, frame sequence and epoch."""
import collections
import csv
import json
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "cross-phase"))
from summarize import exact, leg as compact_leg


def load(path, comment=False):
    with path.open(encoding="utf-8-sig", newline="") as f:
        header = next(csv.reader([next(f)])) if comment else None
        rows = list(csv.DictReader(f))
    return header, [{k: int(v) for k, v in row.items()} for row in rows]


def key(r):
    return (r["epoch"], r["frame"])


def stages(out):
    coverage = {}
    groups = collections.defaultdict(list)
    roles = {}
    for p in sorted(out.glob("drivebench-latency-*.csv")):
        for r in csv.reader(p.open(encoding="utf-8-sig")):
            if r and r[0] == "worker":
                roles[int(r[2])] = r[1]
    for path in sorted(out.glob("ipc-*.csv")):
        name = path.name.split("-")[1]
        header, data = load(path, True)
        if header[0] != "# ipc-boundary-v1":
            raise ValueError(f"unexpected header {header}")
        frequency, pid, tid, attempted, omitted = map(int, header[1:6])
        if attempted != len(data) + omitted:
            raise ValueError(f"incomplete lane {path.name}")
        coverage[path.name] = {"frequency": frequency, "pid": pid, "tid": tid, "attempts": attempted,
                               "omitted": omitted, "identity": header[6], "role": roles.get(tid, "unlabeled")}
        groups[name].append((data, coverage[path.name]))
    return groups, coverage, roles


def stats(ns, threshold=1_000):
    return exact(ns, threshold)


def sched(out, frequency, start, stop, spans):
    result = {}
    path = out / "scheduler.csv"
    status = out / "etw-status.txt"
    if status.exists():
        result["status"] = status.read_text(encoding="utf-8-sig").strip()
    if not path.exists():
        return result
    states = {}
    samples = collections.defaultdict(lambda: collections.defaultdict(list))
    cpu = collections.Counter()
    gc = collections.Counter()
    relevant = collections.defaultdict(list)
    dpc = collections.Counter()
    counts = collections.Counter()
    pauses = {}
    with path.open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            t, tid, pid, core, detail = (int(row[k]) for k in ("tick", "tid", "pid", "cpu", "detail"))
            kind = row["kind"]
            if start <= t <= stop:
                counts[kind] += 1
                if kind in ("dpc", "isr"):
                    dpc[kind] += detail
                if kind.startswith("gc-"):
                    gc[f"{pid}:{kind}"] += 1
            if kind == "gc-suspend-start":
                pauses[pid] = t
            elif kind == "gc-restart-stop" and pid in pauses:
                pause = pauses.pop(pid)
                if start <= pause <= t <= stop:
                    samples[f"pid-{pid}"]["runtime-suspension"].append((t - pause) * 1_000_000 // frequency)
            if kind not in ("in", "out", "ready"):
                continue
            prior = states.get(tid)
            # Numeric KTHREAD_STATE values Ready, Standby and DeferredReady all
            # indicate eligible-to-run states. Waiting is 5. Other states remain unknown.
            if kind == "out":
                state = "ready" if detail in (1, 3, 7) else "blocked" if detail == 5 else "unknown"
            elif kind == "ready":
                state = "ready"
            else:
                state = "running"
            if prior and prior[1] != state and t >= prior[0]:
                a, state_before = prior
                if start <= a <= t <= stop:
                    samples[tid][state_before].append((t - a) * 1_000_000 // frequency)
                if state_before == "running":
                    cpu[tid] += max(0, min(t, stop) - max(a, start))
                for label, lo, hi in spans.get(tid, ()):
                    overlap = max(0, min(hi, t) - max(lo, a))
                    if overlap:
                        relevant[label].append((state_before, overlap))
            if not prior or prior[1] != state:
                states[tid] = (t, state)
    result.update(coverage=(out / "scheduler-coverage.txt").read_text().strip(),
                  counts=dict(counts), dpc_isr_us=dict(dpc), gc=dict(gc),
                  scheduled_ms={tid: round(t * 1000 / frequency, 3) for tid, t in cpu.items()},
                  residency={tid: {k: stats(v) for k, v in lanes.items()} for tid, lanes in samples.items()},
                  overlaps_us={key: {s: sum(x for state, x in pairs if state == s) * 1_000_000 // frequency
                                      for s in set(state for state, _ in pairs)}
                               for key, pairs in relevant.items()})
    return result


def analyze(out, start_after=None):
    result = {"compact": compact_leg(out)}
    g, coverage, roles = stages(out)
    result["coverage"] = coverage
    frequency, start, stop = map(int, (out/"window.txt").read_text().split(","))
    if start_after is not None:
        start = max(start, start_after)
    seconds = (stop-start) / frequency
    result["steady_seconds"] = seconds
    if not g:
        return result
    if any(x["frequency"] != frequency for x in coverage.values()):
        raise ValueError("different monotonic tick frequencies")
    to_us = lambda delta: delta * 1_000_000 // frequency

    slots = {}
    for records, info in g["slot"]:
        name = info["role"]
        if name == "unlabeled":
            name = f"control-{info['tid']}"
        for op, label in enumerate(("CanArm", "Ready", "Availability", "Publish")):
            eligible = [r for r in records if start <= r["attempt"] < stop and r["operation"] == op and r["installed"]]
            if eligible:
                slots[f"{name}/{label}"] = {
                    "calls": len(eligible), "calls_hz": round(len(eligible)/seconds, 3),
                    "allocating_calls": sum(r["allocated"] > 0 for r in eligible),
                    "allocated_bytes": sum(r["allocated"] for r in eligible),
                    "gate_entry_us": stats(to_us(r["entered"] - r["attempt"]) for r in eligible),
                    "owner_inside_gate_us": stats(to_us(r["owner_return"] - r["entered"]) for r in eligible)}
    result["slots"] = slots
    qr = [r["depth_before_take"] for lane, _ in g["queue"] for r in lane if start <= r["dequeue_tick"] <= stop]
    result["depth_before_take"] = dict(collections.Counter(qr))

    assert len(g["write"]) == len(g["read"]) == len(g["output"]) == 1, "unexpected number of frame lanes"
    (writes, wi), (reads, ri), (outputs, oi) = (g[name][0] for name in ("write", "read", "output"))
    assert wi["identity"] == ri["identity"] == oi["identity"], "different pipe instances"
    writes = [r for r in writes if start <= r["selected"] <= stop]
    read = {key(r): r for r in reads}
    prev = {key(b): a for a, b in zip(reads, reads[1:])}
    output = {key(r): r for r in outputs}
    samples = collections.defaultdict(list)
    tails = []
    writer_pending, reader_pending, read_late, preceding_work, joined, fresh = 0, 0, 0, 0, 0, 0
    for w in writes:
        for name, a, b in [
                ("writer_selection_gate", "select_attempt", "selected"),
                ("encoding", "encode_start", "encode_done"),
                ("writer_validation_gate", "validate_attempt", "validate_enter"),
                ("write_call", "write_start", "write_done")]:
            samples[name].append(to_us(w[b]-w[a]))
        samples["admission_to_selection"].append(to_us(w["selected"])-w["accepted_us"])
        if w["pending_calls"]:
            writer_pending += 1
            samples["writer_pending_wait"].append(to_us(w["wait_ticks"]))
        r = read.get(key(w))
        if r is None:
            continue
        joined += 1
        if r["pending_calls"]:
            reader_pending += 1
            samples["reader_pending_wait"].append(to_us(r["wait_ticks"]))
        pair = prev.get(key(w))
        started_late = r["read_start"] > w["write_start"]
        read_late += started_late
        processing_preceding = pair is not None and pair["read_done"] <= w["write_start"] < pair["process_done"]
        preceding_work += processing_preceding
        values = {
            "selection_to_read": r["read_done"]-w["selected"],
            "write_return_to_read_signed": r["read_done"]-w["write_done"],
            "reader_call": r["read_done"]-r["read_start"],
            "reader_decode": r["decode_done"]-r["read_done"],
            "reader_admission_gate": r["admit_enter"]-r["admit_attempt"],
            "reader_gate_owner_work": r["published"]-r["admit_enter"],
            "reader_processing": r["process_done"]-r["read_done"]
        }
        if pair is not None:
            values["next_read_after_previous_process"] = r["read_start"]-pair["process_done"]
        mv = output.get(key(w))
        spans = {"writer": [wi["tid"], w["write_start"], w["write_done"]],
                 "reader": [ri["tid"], r["read_start"], r["process_done"]]}
        if mv:
            fresh += 1
            values.update(movement_selection=mv["selected"]-mv["eligible"],
                          movement_selection_gate=mv["select_enter"]-mv["select_attempt"],
                          submit=mv["submit_done"]-mv["submit_start"],
                          verify=mv["verify_done"]-mv["verify_start"])
            if mv["wait_return"]:
                values["last_wake_to_selection"] = mv["selected"]-mv["wait_return"]
                if mv["wake"] in (2, 258) and mv["wait_due"]:
                    values["last_deadline_to_wake"] = mv["wait_return"]-mv["wait_due"]
            spans["movement"] = [oi["tid"], mv["eligible"], mv["selected"]]
        for name, ticks in values.items():
            samples[name].append(to_us(ticks))
        largest = max(values["selection_to_read"], values["reader_processing"],
                      values.get("movement_selection", 0), w["write_done"]-w["write_start"])
        tails.append({"frame":w["frame"], "epoch":w["epoch"], "net_seq":w["net_seq"], "session":w["session"],
                      "largest_us":to_us(largest), "detail_us":{k:to_us(v) for k,v in values.items()},
                      "read_started_after_write_start":started_late, "previous_frame_processing":processing_preceding,
                      "spans":spans})
    result["frames"] = dict(armed_writes=len(writes), reader_joins=joined, fresh_joins=fresh, writer_pending=writer_pending,
                            reader_pending=reader_pending, reader_started_after_write=read_late,
                            previous_processing_at_write=preceding_work)
    result["metrics"] = {name: stats(values, 100 if name == "selection_to_read" else 1_000) for name, values in samples.items()}
    result["tails"] = sorted(tails, key=lambda item: item["largest_us"], reverse=True)[:10]
    by_tid = collections.defaultdict(list)
    for row in result["tails"]:
        for kind, (tid, lo, hi) in row["spans"].items():
            by_tid[tid].append((f'{row["frame"]}/{kind}', lo, hi))
    result["scheduler"] = sched(out, frequency, start, stop, by_tid)
    return result


if __name__ == "__main__":
    root = Path(sys.argv[1])
    results = {}
    for out in sorted(p for p in root.iterdir() if p.is_dir() and (p/"peer.txt").exists()):
        try:
            results[out.name] = analyze(out)
        except (OSError, ValueError, KeyError, AssertionError) as error:
            results[out.name] = {"error": f"{type(error).__name__}: {error}"}
    print(json.dumps(results, indent=2))
