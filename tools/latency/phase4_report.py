"""Summarize Windows engineering captures. Compact histograms include warmup."""
import csv
import math
import sys
from collections import Counter
from pathlib import Path

METRICS = {
    "Receiver": ("socket-read-gap", "queue", "state-gate", "decode-auth", "admission"),
    "Bridge": ("accept-to-write", "pipe-write"),
    "HostRead": ("frame-to-read", "read-to-admission-return"),
    "HostCompleted": ("completion-gap", "fresh-gap", "backend-submit", "verification", "eligible-to-selection"),
    "HostMovementWait": ("movement-wait-overshoot", "native-timer-overshoot", "managed-wait-overshoot", "native-wait-timeout-overshoot"),
    "FeedbackSent": ("send-gap", "generation-to-send", "socket-send"),
    "FeedbackProcessing": ("generation-to-worker", "send-deadline-late", "intentional-pacing"),
}


WORKERS = (
    "ReceiveWorker.Read", "ReceiveWorker.Process", "<Pump>", "<FeedbackLoop>", "<WatchLoop>",
    "<Supervise>", "ProcessDatagram", "InputPacket.Authentic", "Wire.Authentic", "Admission.Admit",
    "FeedbackCadence.Offer", "NativeFeedbackSend.Send", "HostFrameReader.ReadDedicated",
    "HostFrameReader.Process", "OutputLoop.Run", "OutputLoop.Accept", "OutputLoop.Select",
    "NativePipeIo.Transfer", "VigemBackend.Submit", "VigemBackend.Observe",
    "HostStatusMailbox.Publish", "HostWorkerCheckpoint.Mark", "CompactLatencyTrace.Add",
)


def recorded_intervals(data, role):
    """Only join intervals measured where this worker would do the work."""
    points = {
        "udp-ingress": ("Receiver", lambda r: (int(r[5])-int(r[10]), int(r[5]))),
        "udp-admission": ("Receiver", lambda r: (int(r[5]), int(r[9]))),
        "ipc-writer": ("Bridge", lambda r: (int(r[8]), int(r[7]))),
        "ipc-reader": ("HostRead", lambda r: (int(r[6]), int(r[7]) or int(r[5]))),
        "controller-output": ("HostGapPostWake", lambda r: (int(r[6]), int(r[10]))),
        "udp-feedback": ("FeedbackProcessing", lambda r: (int(r[5]), int(r[8]))),
    }
    if role not in points:
        return []
    stage, bounds = points[role]
    return [(*bounds(r), stage, r[3]) for r in data if r[:2] == ["outlier", stage]]


def rows(filename):
    with filename.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.reader(stream))


def summary(path):
    result = [(path / "process-metrics.txt").read_text().strip(), (path / "workload.txt").read_text().strip()]
    window = dict(item.split("=") for item in result[1].split())
    start, stop = (int(window[key]) for key in ("start_us", "stop_us"))
    for process in ("receiver", "host"):
        data = rows(next(p for p in path.glob(f"drivebench-latency-{process}-*.csv")
                         if not p.name.endswith((".windows.csv", ".detail.csv"))))
        workers = {row[2]: row[1] for row in data if row[0] == "worker"}
        coverage = {r[1]: r[2:] for r in data if r[0] == "coverage"}
        limits = next(r[1:] for r in data if r[0] == "histogram_upper_bounds_exclusive_us")
        boundaries = [0] + [int(n) for n in limits if n != "inf"]
        result.extend(",".join(r) for r in data if r[0] in {"execution_profile", "host_runtime", "host_movement_wait", "process", "worker"})

        def quantile(counts, fraction):
            remaining = math.ceil(sum(counts) * fraction)
            for index, count in enumerate(counts):
                remaining -= count
                if remaining <= 0:
                    return f"{boundaries[index]}..{limits[index] if index < len(limits) else '+'}"
            return "-"

        for r in data:
            if r[0] != "metric" or r[1] not in METRICS or int(r[2]) >= len(METRICS[r[1]]):
                continue
            name = METRICS[r[1]][int(r[2])]
            counts = [int(value) for value in r[4:]]
            tails = ",".join(str(sum(counts[boundaries.index(threshold):])) for threshold in (10_000, 20_000, 50_000))
            result.append(f"{name}: n={sum(counts)} p50/p95/p99_us=" +
                          "/".join(quantile(counts, p) for p in (.5, .95, .99)) +
                          f" max_us={r[3]} count_ge_10/20/50ms={tails}")

        def count(stage):
            return int(coverage.get(stage, [0])[0])

        if process == "receiver":
            sent, coalesced, overwritten = map(count, ("FeedbackSent", "FeedbackCoalesced", "FeedbackOverwrite"))
            total = sent + coalesced + overwritten
            result.append(f"feedback sent={sent} replaced_by_worker={coalesced} replaced_in_channel={overwritten} " +
                          f"replacement_pct={(coalesced+overwritten)/max(1,total)*100:.2f}")
            for row in data:
                if row[:2] == ["category", "ReceiverArmed"]:
                    result.append(f"armed_admission_category code={row[2]} count={row[3]}")
                elif row[:2] == ["outlier", "IngressTotals"]:
                    result.append(f"receiver_ingress_total read={row[5]} overflow={row[6]} "
                                  f"invalid={row[7]} suspended={row[8]} recovered={row[9]}")
        else:
            for row in data:
                if row[:2] == ["category", "HostMovementWait"]:
                    result.append(f"movement_wait_category code={row[2]} count={row[3]}")
                elif row[:2] == ["category", "HostCompleted"]:
                    result.append(f"host_verification_category code={row[2]} count={row[3]}")
        gaps = [(int(r[5])-int(r[9]), r) for r in data if r[:2] == ["outlier", "HostGapAdmission"] and int(r[9]) > 0]
        wakes = [(int(r[10])-int(r[6]), r) for r in data if r[:2] == ["outlier", "HostGapPostWake"] and int(r[6]) and int(r[10])]
        for name, incidents in (("pending-eligible", gaps), ("post-wake", wakes)):
            if process == "host":
                result.append(f"{name}: retained_n={len(incidents)} retained_max_us={max((lag for lag, _ in incidents), default=0)}")
        result.append("coverage " + " ".join(f"{name}={count(name)}/omitted:{coverage[name][4]}/overwritten:{coverage[name][3]}"
                                            for name in METRICS if name in coverage))
        event_file = path / process / "runtime-events.csv"
        if not event_file.exists():
            continue
        with event_file.open(newline="", encoding="utf-8-sig") as stream:
            events = list(csv.DictReader(stream))
        stats = Counter()
        method_tiers = {}
        started = {}
        spans = []
        gc_start = None
        for event in events:
            at = int(event["qpc_us"])
            thread, kind, tier, method = (event[k] for k in ("thread", "event", "tier", "method"))
            if kind == "gc-start" and start <= at <= stop:
                stats[f"GC_gen{tier}"] += 1
            if kind == "allocation-tick" and start <= at <= stop:
                stats["allocation_sampled_B"] += int(tier)
            if kind == "suspend-start":
                gc_start = at
            if kind == "restart-complete" and gc_start is not None:
                stats["gc_pause_n"] += 1
                stats["gc_pause_max_us"] = max(stats["gc_pause_max_us"], at-gc_start)
                gc_start = None
            if kind.startswith("tiered-"):
                result.append(f"{process} {kind}={tier}")
            key = thread, method
            if kind == "jit-start":
                started[key] = at
            elif kind == "jit-load":
                role = workers.get(thread, "unclassified")
                stats[f"{tier}/{role}"] += 1
                for name in WORKERS:
                    if name in method:
                        method_tiers.setdefault(name, Counter())[tier] += 1
                begin = started.pop(key, None)
                if begin is not None and method.startswith("DriveBench."):
                    spans.append((at-begin, begin, at, role, tier, method, thread))
        result.append(process + " " + (path / process / "runtime-coverage.txt").read_text().strip() + " " +
                      " ".join(f"{key}={value}" for key, value in sorted(stats.items())))
        for method, tiers in sorted(method_tiers.items()):
            result.append(f"method {process} {method} " + ",".join(f"{tier}={count}" for tier, count in sorted(tiers.items())))
        active = [s for s in spans if s[3] != "unclassified" and start <= s[1] <= stop]
        selected = sorted(set([s for s in spans if "OSR" in s[4]] + sorted(active, reverse=True)[:5]), reverse=True)
        for duration, begin, end, role, tier, method, thread in selected[:16]:
            overlap = [(min(b, end) - max(a, begin), stage, seq)
                       for a, b, stage, seq in recorded_intervals(data, role)
                       if a and b and max(a, begin) < min(b, end)]
            matches = ",".join(f"{stage}/{seq}/{us}us"
                               for us, stage, seq in sorted(overlap, reverse=True)[:5])
            result.append(f"compile {process}/{role} tid={thread} {tier} {method} active_s={(begin-start)/1e6:.3f} "
                          f"duration_us={duration} retained_overlap={matches or '-'}")
    peer = [int(r[0]) for r in rows(path / "peer-feedback.csv")[1:] if start <= int(r[0]) <= stop]
    intervals = sorted(b-a for a, b in zip(peer, peer[1:]))
    if intervals:
        result.append(f"peer-receipt n={len(peer)} p95_us={intervals[math.ceil(len(intervals)*.95)-1]} " +
                      f"p99_us={intervals[math.ceil(len(intervals)*.99)-1]} max_us={intervals[-1]}")
    return "\n".join(result)


if __name__ == "__main__":
    print(summary(Path(sys.argv[1])))
