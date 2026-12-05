"""Summarize engineering-only five-minute Windows samples and same-clock pipeline joins."""
import csv
import math
import sys
from collections import defaultdict
from pathlib import Path

from phase4_report import METRICS, rows, summary

STAGES = {
    "Receiver": {"socket-read-gap", "queue", "decode-auth", "admission"},
    "Bridge": {"accept-to-write", "pipe-write"},
    "HostRead": {"frame-to-read", "read-to-admission-return"},
    "HostCompleted": {"completion-gap", "fresh-gap", "backend-submit", "verification"},
    "FeedbackSent": {"generation-to-send", "send-gap", "socket-send"},
    "FeedbackProcessing": {"generation-to-worker", "send-deadline-late", "intentional-pacing"},
}


def percentile(data, p):
    return data[max(0, math.ceil(len(data) * p) - 1)]


def window_report(folder):
    """Use separate histograms. Each boundary starts new prior-report state."""
    for role in ("receiver", "host"):
        for file in folder.glob(f"drivebench-latency-{role}-*.windows.csv"):
            yield f"windows process={role}"
            bounds = []
            for row in rows(file):
                stage = row[1] if len(row) > 1 else ""
                if row[0] == "window":
                    yield f"window {row[1]} {row[2]}..{row[3]}"
                elif row[0] == "histogram_upper_bounds_exclusive_us":
                    bounds = [0] + [int(n) for n in row[1:] if n != "inf"]
                elif row[0] == "metric" and stage in STAGES:
                    index = int(row[2])
                    if index >= len(METRICS[stage]) or METRICS[stage][index] not in STAGES[stage]:
                        continue
                    counts = list(map(int, row[4:]))
                    n = sum(counts)
                    goal = math.ceil(n * .99)
                    bucket = next((i for i in range(len(counts)) if sum(counts[:i+1]) >= goal), 0)
                    upper = bounds[bucket + 1] if bucket + 1 < len(bounds) else "+"
                    tail = ",".join(str(sum(counts[bounds.index(limit):])) for limit in (20_000, 30_000, 50_000))
                    yield (f"{METRICS[stage][index]} n={n} p99_us={bounds[bucket]}..{upper} "
                           f"max_us={row[3]} ge20/30/50ms={tail}")
                elif row[:3] == ["category", "ReceiverArmed", "12"]:
                    yield f"armed_packet_age_rejections={row[3]}"
                elif row[0] == "coverage" and stage in ("FeedbackCoalesced", "FeedbackOverwrite"):
                    yield f"{stage} replaced={row[2]}"
                elif row[:2] == ["outlier", "HostGapAdmission"] and int(row[9]) > 0:
                    yield f"retained_eligible_to_selection_us={int(row[5])-int(row[9])} host_frame={row[3]}"
                elif row[:2] == ["outlier", "HostGapPostWake"] and int(row[6]) and int(row[10]):
                    delay = int(row[10])-int(row[6])
                    if delay >= 5000:
                        yield f"retained_post_wake_us={delay} host_frame={row[3]}"
                elif row[0] == "managed":
                    yield ",".join(row)


def detail_report(folder):
    if not (folder / "peer-input.csv").is_file():
        return
    data = defaultdict(list)
    for file in folder.glob("drivebench-latency-*.detail.csv"):
        for row in rows(file):
            if row[0] == "sample":
                data[row[1]].append(row)
            elif row[0] == "detail_coverage":
                yield ",".join(row)
    source = {int(row[0]): tuple(map(int, row[1:])) for row in rows(folder / "peer-input.csv")[1:]}
    admitted = {int(r[3]): r for r in data["Receiver"] if (int(r[12]) & 5) == 5}
    bridges = {int(r[3]): r for r in data["Bridge"]}
    read = {(r[4], int(r[3])): r for r in data["HostRead"] if int(r[12]) & 1}
    completed = {}
    for r in data["HostCompleted"]:
        if int(r[12]) & 15 == 1:  # LeaseState.Armed
            completed.setdefault((r[4], int(r[3])), r)
    stats = defaultdict(list)
    for seq in admitted.keys() & bridges.keys() & source.keys():
        receiver, bridge = admitted[seq], bridges[seq]
        if receiver[2] != bridge[2]:
            continue
        key = bridge[4], int(bridge[5])
        if key not in read or key not in completed:
            continue
        rcv, entered, acquired, decoded, accepted = map(int, receiver[5:10])
        write, written = map(int, bridge[6:8])
        host_read, _, host_admit = map(int, read[key][5:8])
        submit, returned, verified, selected = map(int, completed[key][5:9])
        due, encoded_at, send, sent = source[seq]
        for name, delta in {
            "synthetic_peer_due_to_encode": encoded_at - due,
            "synthetic_peer_encode_to_send": send - encoded_at,
            "synthetic_udp_send_call": sent - send,
            "synthetic_send_start_to_windows_receive": rcv - send,
            "receiver_socket_to_admission_entry": entered - rcv,
            "receiver_state_gate": acquired - entered,
            "receiver_decode_and_authentication": decoded - acquired,
            "receiver_admission": accepted - decoded,
            "acceptance_to_pipe_write": write - accepted,
            "pipe_write_return": written - write,
            "pipe_write_start_to_host_read": host_read - write,
            "host_read_to_admission_return": host_admit - host_read,
            "host_read_to_selection": selected - host_read,
            "selection_to_backend_start": submit - selected,
            "dry_run_submission": returned - submit,
            "dry_run_readback": verified - returned,
            "synthetic_send_start_to_submission": submit - send,
            "synthetic_encode_start_to_readback": verified - encoded_at,
        }.items():
            # Inconsistent samples or overlapping clocks are visible in coverage.
            if delta >= 0:
                stats[name].append(delta)
    yield f"same_clock_pipeline offered={len(source)} accepted={len(admitted)} bridge={len(bridges)} outputs={len(completed)}"
    for name, data in stats.items():
        data.sort()
        yield (f"{name} n={len(data)} p50/p95/p99/max_us="
               f"{percentile(data,.5)}/{percentile(data,.95)}/{percentile(data,.99)}/{data[-1]}")


def retained_evidence(folder):
    """Summarize authority counters and the largest retained armed Host gaps."""
    for file in sorted(folder.glob("drivebench-latency-*.csv")):
        if file.name.endswith((".windows.csv", ".detail.csv")):
            continue
        data = rows(file)
        for r in data:
            if r[:2] == ["category", "ReceiverArmed"]:
                yield f"armed_admission_category code={r[2]} count={r[3]}"
            if r[:2] == ["outlier", "IngressTotals"]:
                yield (f"receiver_ingress_total read={r[5]} overflow={r[6]} "
                       f"invalid={r[7]} suspended={r[8]} recovered={r[9]}")
        phases = {(r[1], r[4], r[3], r[5]): r for r in data
                  if r[0] == "outlier" and r[1].startswith("HostGap")}
        gaps = [r for r in data if r[:2] == ["outlier", "HostCompleted"] and
                int(r[12]) & 15 == 1 and max(int(r[10]), int(r[11])) >= 50_000]
        for r in sorted(gaps, key=lambda r: max(int(r[10]), int(r[11])), reverse=True)[:12]:
            seq, pipe, selected = r[3], r[4], r[8]
            wait = phases.get(("HostGapWait", pipe, seq, selected))
            wake = phases.get(("HostGapPostWake", pipe, seq, selected))
            admission = phases.get(("HostGapAdmission", pipe, seq, selected))
            evidence = [
                f"completion_us={r[10]}", f"fresh_us={r[11]}", f"frame={seq}",
                f"selection_us={selected}", f"backend_us={int(r[6])-int(r[5])}",
            ]
            if wait and int(wait[6]) and int(wait[8]):
                evidence.append(f"last_wait_minus_deadline_us={int(wait[8])-int(wait[6])}")
            if wake and int(wake[6]) and int(wake[10]):
                evidence.append(f"post_wake_us={int(wake[10])-int(wake[6])}")
            if admission:
                evidence.append(f"output_action_code={admission[12]}")
                if int(admission[9]):
                    evidence.append(f"pending_eligible_us={int(selected)-int(admission[9])}")
            yield "retained_armed_gap " + " ".join(evidence)


if __name__ == "__main__":
    path = Path(sys.argv[1])
    if sys.argv[2:] == ["--evidence-only"]:
        print("\n".join(retained_evidence(path)))
        sys.exit()
    print(summary(path))
    print("\n".join(window_report(path)))
    print("\n".join(detail_report(path)))
    if (path / "receiver-counters.csv").is_file():
        print((path / "receiver-counters.csv").read_text().strip())
