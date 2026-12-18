#!/usr/bin/env python3
"""Join DriveBench latency sidecars and report application-stage timings."""
import argparse
import csv
import math
import statistics
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path

DRIFT = 0.0005  # Matches ClockModel's drift allowance.
MAX_TOUCH_LOOKBACK_US = 1_000_000


@dataclass(frozen=True)
class Send:
    published: int
    touch_publication: int
    wake: int
    wake_gap: int
    encode: int
    encoded: int
    send: int
    submitted: int
    produced: int
    source: int
    armed: int


@dataclass(frozen=True)
class PcRow:
    a: int
    b: int
    c: int
    d: int
    e: int
    lower: int
    upper: int
    flags: int


def read_trace(path):
    """Windows files contain batch checkpoints. A killed host may leave a partial tail."""
    with path.open(encoding="utf-8", newline="") as file:
        reader = csv.reader(file)
        header = next(reader, [])
        if len(header) != 2 or header[0] != "drivebench-latency-v1":
            raise ValueError(f"{path}: invalid trace header")
        kind = header[1]
        if kind not in ("android", "receiver", "host"):
            raise ValueError(f"{path}: unknown trace type {kind}")
        rows, coverage, build, events, event_coverage = [], None, None, [], None
        for row in reader:
            if row and row[0] == "build":
                build = row
            elif kind == "android" and row and row[0] == "event-coverage":
                event_coverage = tuple(map(int, row[1:]))
            elif kind == "android" and row and row[0] in ("feedback", "feedbackWarning", "gyro"):
                events.append(row)
            elif row and row[0] == "coverage":
                expected = 5 if kind == "android" else 3
                if len(row) != expected:
                    break  # Incomplete last line.
                try:
                    coverage = tuple(map(int, row[1:]))
                except ValueError:
                    break
            else:
                rows.append(row)
        if coverage is None:
            raise ValueError(f"{path}: no completed capture checkpoint")
        if kind != "android":
            rows = rows[:coverage[0]]
            if len(rows) != coverage[0]:
                raise ValueError(f"{path}: truncated completed checkpoint")
        elif len(rows) != min(coverage[0], coverage[3]) + min(coverage[1], coverage[3]) - coverage[2]:
            raise ValueError(f"{path}: truncated Android export")
        if event_coverage and len(event_coverage) == 3 and len(events) == min(event_coverage[0], event_coverage[2]) - event_coverage[1]:
            rows.extend(events)
            rows.append(["event-coverage", *map(str, event_coverage)])
        elif events or event_coverage:
            raise ValueError(f"{path}: truncated Android event export")
        if build:
            rows.append(build)
    return kind, rows, coverage


def clock_range(pc_at, phone_earliest, phone_latest, rx, pc_latest=None):
    """Bound elapsed time using PC-minus-phone offset and a phone-clock event interval."""
    if not rx.flags & 2 or rx.lower > rx.upper or phone_latest < phone_earliest:
        return None
    elapsed_from_clock_sample = max(0, rx.e - (phone_earliest + rx.lower),
                                    phone_latest + rx.upper - rx.e)
    extra = math.ceil(elapsed_from_clock_sample * DRIFT / (1 - DRIFT))
    lower = pc_at - (phone_latest + rx.upper + extra)
    upper = pc_at - (phone_earliest + rx.lower - extra)
    if pc_latest is not None:
        lower, upper = -upper - (pc_latest - pc_at), -lower
    if upper < 0:
        return None  # Incompatible clocks/events. Do not manufacture a zero sample.
    return max(0, lower), upper


class Report:
    def __init__(self):
        self.metrics = defaultdict(list)
        self.ranges = defaultdict(list)
        self.coverage = defaultdict(int)

    def elapsed(self, name, end, start):
        if 0 < start <= end:
            self.metrics[name].append(end - start)
        elif start:
            self.coverage["invalid local intervals omitted"] += 1

    def bounded(self, name, pc_at, earliest, latest, rx, pc_latest=None):
        bounds = clock_range(pc_at, earliest, latest, rx, pc_latest)
        if bounds is None:
            self.coverage[f"{name} omitted (clock estimate unavailable or inconsistent)"] += 1
        else:
            self.ranges[name].append(bounds)

    def print(self):
        print("Stage latency in ms (median, P95, P99, max). Counts precede distributions.")
        for name, samples in self.metrics.items():
            print(f"{name}: n={len(samples)}  {percentiles(samples)}")
        for name, bounds in self.ranges.items():
            lower, upper = zip(*bounds)
            print(f"{name}: n={len(bounds)}  lower [{percentiles(lower)}]  upper [{percentiles(upper)}]")
        print("\nCoverage")
        for name, value in self.coverage.items():
            print(f"{name}: {value}")


def percentiles(samples):
    ordered = sorted(samples)
    values = [statistics.median(ordered),
              ordered[math.ceil(.95 * len(ordered)) - 1],
              ordered[math.ceil(.99 * len(ordered)) - 1], ordered[-1]]
    return "  ".join(f"{value / 1000:.3f}" for value in values)


def analyze(paths, target_hz=None):
    report = Report()
    publications, sends, bridge, reads, submissions = {}, {}, {}, {}, {}
    phone_feedback, pc_feedback, previous_gyro = {}, {}, {}
    warnings = []
    received = defaultdict(list)
    android_count = 0
    for path in paths:
        kind, rows, coverage = read_trace(path)
        report.coverage[f"{path.name} records"] = len(rows)
        if kind == "android":
            android_count += 1
            if android_count > 1:
                raise ValueError("Provide one Android export per report")
            published, sent, incomplete, capacity = coverage
            report.coverage["Android records beyond capacity or incomplete"] += (
                max(0, published - capacity) + max(0, sent - capacity) + incomplete)
            if published >= capacity or sent >= capacity:
                report.coverage[f"{path.name} reached capacity"] = 1
        elif coverage[0] >= coverage[1]:
            report.coverage[f"{path.name} reached capacity"] = 1
        for stage, *row in rows:
            if stage == "build":
                report.coverage[f"{path.name} build"] = " ".join(row).strip()
            elif stage == "event-coverage" and kind == "android":
                claimed, incomplete, capacity = map(int, row)
                report.coverage["Android diagnostic events beyond capacity or incomplete"] = max(0, claimed - capacity) + incomplete
            elif kind == "android" and stage == "publication":
                pub, touch, count = map(int, row)
                publications[pub] = touch
                report.coverage["eligible Android callbacks coalesced before publication"] += count - 1
                report.elapsed("Touch callback → snapshot publication", pub, touch)
            elif kind == "android" and stage == "send":
                session, sequence, *fields = map(int, row)
                sends[session, sequence] = Send(*fields)
            elif kind == "android" and stage == "feedback":
                session, sequence, at, validated, processed, echoed, _ = map(int, row)
                phone_feedback[session, sequence] = at, validated, processed, echoed
            elif kind == "android" and stage == "feedbackWarning":
                session, _, at, _, _, _, visible = map(int, row)
                warnings.append((session, at, visible))
            elif kind == "android" and stage == "gyro":
                session, source, at, _, _, _, valid = map(int, row)
                report.elapsed("Android gyro callback gap", at, previous_gyro.get(session, 0))
                previous_gyro[session] = at
                if valid:
                    report.elapsed("Android gyro hardware timestamp → callback", at, source)
                else:
                    report.coverage["Android gyro samples rejected at callback"] += 1
            elif kind != "android":
                session, sequence, pipe, *fields = row
                key = int(session), int(sequence)
                item = PcRow(*map(int, fields))
                if kind == "receiver" and stage == "Receiver":
                    received[key].append(item)
                elif kind == "receiver" and stage == "Bridge":
                    bridge[key] = ((pipe, item.a), item)
                elif kind == "host" and stage == "HostRead":
                    reads[pipe, key[1]] = item
                elif kind == "host" and stage == "HostSubmit":
                    submissions[pipe, key[1]] = item
                elif kind == "host" and stage == "HostGap":
                    report.elapsed("Host long completion interval", item.b, item.a)
                    if item.c:
                        report.elapsed("Host last wait within long interval", item.e, item.c)
                        report.metrics["Host last wait overdue within long interval"].append(max(0, item.e - item.d))
                    report.elapsed("Host final selection gate entry to sample within long interval", item.upper, item.lower)
                elif kind == "host" and stage == "HostTransition":
                    report.coverage[f"Host submitted lease state {item.flags & 15} / Start {bool(item.flags & 16)}"] += 1
                elif kind == "host" and stage == "HostSlowReport":
                    report.elapsed("Host slow unpaired report, submit call", item.b, item.a)
                    report.elapsed("Host slow unpaired report, readback and completion", item.c, item.b)
                elif kind == "receiver" and stage == "FeedbackSent":
                    pc_feedback[key] = item
                else:
                    raise ValueError(f"{path}: unexpected stage {stage}")
            else:
                raise ValueError(f"{path}: unexpected stage {stage}")

    # PC timestamps are from socket receipt. Use one earliest authenticated read
    # per sequence and keep separate streams for each receiver session.
    first_read = {key: min(rows, key=lambda row: row.a) for key, rows in received.items()}
    previous_arrival, highest_sequence = {}, {}
    pc_arrivals = defaultdict(list)
    for key, rx in sorted(first_read.items(), key=lambda item: item[1].a):
        session, sequence = key
        if sequence < highest_sequence.get(session, 0):
            report.coverage["PC authenticated sequences arriving out of order"] += 1
        highest_sequence[session] = max(sequence, highest_sequence.get(session, 0))
        previous = previous_arrival.get(session)
        if previous:
            last_key, last_at = previous
            gap = rx.a - last_at
            report.elapsed("PC authenticated arrival gap", rx.a, last_at)
            if target_hz and gap * target_hz < 750_000:
                report.coverage["PC arrival gaps below 75% of target period"] += 1
            if sequence == last_key[1] + 1 and key in sends and last_key in sends:
                send_gap = sends[key].submitted - sends[last_key].submitted
                if send_gap > 0:
                    report.metrics["PC arrival spacing variation relative to Android submission"].append(abs(gap - send_gap))
        previous_arrival[session] = (key, rx.a)
        pc_arrivals[session].append((rx.a, rx.flags))

    if target_hz:
        # Keep zero counts visible for A/B comparisons.
        for counter in ("Android UDP submission gaps below 75% of target period",
                        "PC arrival gaps below 75% of target period"):
            report.coverage.setdefault(counter, 0)
    report.coverage.setdefault("PC authenticated sequences arriving out of order", 0)
    report.coverage.setdefault("Android armed submissions reusing the previous snapshot", 0)

    accepted = {}
    for key, samples in received.items():
        for rx in sorted(samples, key=lambda row: row.a):
            report.coverage["authenticated UDP reads"] += 1
            report.elapsed("PC socket read → admission worker (ingress queue)", rx.b, rx.a)
            report.elapsed("PC admission lock wait", rx.c, rx.b)
            report.elapsed("PC authentication and decode", rx.d, rx.c)
            report.elapsed("PC authentication → admission decision", rx.e, rx.d)
            if rx.flags & 1:
                accepted.setdefault(key, rx)
                report.elapsed("PC socket read → accepted input", rx.e, rx.a)
            else:
                report.coverage["authenticated inputs rejected by admission"] += 1
                if rx.flags >> 8 == 12:
                    report.coverage["PC PacketAge rejections"] += 1

    submitted_frames = {}
    timer_signals = defaultdict(int)
    for frame, read in reads.items():
        if not read.flags & 1:
            report.coverage["host frames rejected by the lease"] += 1
            continue
        submit = submissions.get(frame)
        if not submit:
            report.coverage["accepted host reads without captured submission"] += 1
            continue
        backend = "ViGEm" if submit.flags & 1 else "dry-run backend"
        report.elapsed(f"Host read → {backend} submission", submit.b, read.a)
        report.elapsed(f"Host read → {backend} call", submit.a, read.a)
        report.elapsed(f"{backend} call duration", submit.b, submit.a)
        if submit.c:
            report.elapsed(f"{backend} readback and completion", submit.c, submit.b)
        if submit.d:  # Added by Host 0.3.12. Older captures keep the unsplit stages.
            report.elapsed(f"Host read → {backend} report selection", submit.d, read.a)
            report.elapsed(f"Host {backend} report selection → submission", submit.b, submit.d)
            report.elapsed(f"Host {backend} report selection → call", submit.a, submit.d)
            ready = max(read.a, submit.e, submit.lower)
            report.elapsed(f"Host {backend} report eligible → selected", submit.d, ready)
            if submit.e > read.a:
                report.elapsed(f"Host {backend} movement spacing remaining at read", submit.e, read.a)
            report.coverage["submissions with precise movement timer available"] += bool(submit.flags & 2)
            timer_signals[frame[0]] = max(timer_signals[frame[0]], submit.upper)
        submitted_frames[frame] = (submit.b, backend)
    if timer_signals:
        report.coverage["precise timer wake signals by last matched host submission"] = sum(timer_signals.values())

    applied = {}
    for key, (frame, write) in bridge.items():
        rx, read = accepted.get(key), reads.get(frame)
        report.elapsed("PC pipe write call duration", write.c, write.b)
        if rx:
            report.elapsed("PC input accepted → pipe write call", write.b, rx.e)
        if not read:
            report.coverage["pipe writes without captured host read"] += 1
            continue
        report.elapsed("PC pipe write call → host read", read.a, write.b)
        if rx:
            report.elapsed("PC input accepted → host read", read.a, rx.e)
            if frame in submitted_frames:
                end, backend = submitted_frames[frame]
                report.elapsed(f"PC socket read → {backend} submission", end, rx.a)
                report.elapsed(f"PC input accepted → {backend} submission", end, rx.e)
                applied[key] = (end, backend, rx)

    previous_send = {}
    first_armed_phone = {}
    touched, applied_touches = set(), set()
    for key, send in sorted(sends.items(), key=lambda entry: entry[1].submitted):
        session, _ = key
        if send.wake_gap > 0:
            report.metrics["Android sender wake gap"].append(send.wake_gap)
        previous = previous_send.get(session)
        if previous:
            report.elapsed("Android UDP submission gap", send.submitted, previous.submitted)
            if target_hz and (send.submitted - previous.submitted) * target_hz < 750_000:
                report.coverage["Android UDP submission gaps below 75% of target period"] += 1
        previous_send[session] = send
        report.elapsed("Android sender wake → UDP submission", send.submitted, send.wake)
        report.elapsed("Android UDP encoding", send.encoded, send.encode)
        report.elapsed("Android encoding complete → socket call", send.send, send.encoded)
        report.elapsed("Android socket send call duration", send.submitted, send.send)
        report.elapsed("Android snapshot publication → UDP submission", send.submitted, send.published)
        if send.armed:
            first_armed_phone.setdefault(session, send.submitted)
            report.coverage["Android armed submissions"] += 1
            if previous and previous.armed and send.produced > 0 and send.produced == previous.produced:
                report.coverage["Android armed submissions reusing the previous snapshot"] += 1
            report.elapsed("Android input snapshot age at UDP submission", send.submitted, send.produced)
            report.elapsed("Android oldest input source age at UDP submission", send.submitted, send.source)
        if key in first_read:
            # First authenticated read can include a sample that was rejected by admission.
            rx = first_read[key]
            report.bounded("Android socket submission → PC socket read estimate",
                           rx.a, send.send, send.submitted, rx)
        pub = send.touch_publication
        touch = publications.get(pub)
        if touch is None or not 0 <= send.submitted - touch <= MAX_TOUCH_LOOKBACK_US:
            continue
        if pub not in touched:
            touched.add(pub)
            report.elapsed("Touch callback → first UDP submission carrying it", send.submitted, touch)
            report.elapsed("Touch publication → first UDP submission carrying it", send.submitted, pub)
        if pub in applied_touches or key not in applied:
            continue
        end, backend, rx = applied[key]
        applied_touches.add(pub)
        report.bounded(f"Touch callback → first {backend} submission estimate", end, touch, touch, rx)

    last_feedback = {}
    for key, (at, validated, processed, echoed) in sorted(phone_feedback.items(), key=lambda entry: entry[1][0]):
        session, _ = key
        report.elapsed("Android authenticated feedback receipt gap", at, last_feedback.get(session, 0))
        last_feedback[session] = at
        report.elapsed("Android feedback receipt → authentication", validated, at)
        report.elapsed("Android feedback authentication → processed", processed, validated)
        if key in pc_feedback:
            pc = pc_feedback[key]
            report.coverage["authenticated feedback records matched to a PC send"] += 1
            if pc.d == echoed and (rx := first_read.get((session, echoed))):
                # Send start and return bound the best available PC socket timestamps.
                report.bounded("PC feedback socket submission → Android socket receipt estimate",
                               pc.b, at, at, rx, pc_latest=pc.c)
    last_pc_feedback = {}
    for key, pc in sorted(pc_feedback.items(), key=lambda entry: entry[1].b):
        session, _ = key
        report.elapsed("PC feedback due → socket send", pc.b, pc.lower)
        report.elapsed("PC feedback selected input receipt → socket send", pc.b, pc.a)
        report.elapsed("PC feedback socket send duration", pc.c, pc.b)
        report.elapsed("PC feedback socket send gap", pc.b, last_pc_feedback.get(session, 0))
        last_pc_feedback[session] = pc.b
    warning_timeline = defaultdict(list)
    for session, at, visible in sorted(warnings, key=lambda event: event[1]):
        baseline = first_armed_phone.get(session)
        if baseline:
            state = "shown" if visible else "cleared"
            warning_timeline[session].append(f"{(at - baseline) / 1e6:.3f}s {state}")
    for session, timeline in warning_timeline.items():
        report.coverage[f"Android feedback warnings, session {session}, elapsed from first recorded armed send"] = ", ".join(timeline)
    report.coverage["rendered Android feedback warning transitions"] = len(warnings)
    for session, arrivals in pc_arrivals.items():
        origin = next((at for at, flags in arrivals if flags & 5 == 5), None)
        if origin is not None:
            by_window, stale = defaultdict(list), defaultdict(int)
            for (before, prior_flags), (at, flags) in zip(arrivals, arrivals[1:]):
                if at >= origin and flags >> 8 == 12 and not flags & 1:
                    stale[(at - origin) // 120_000_000] += 1
                if before >= origin and prior_flags & 4 and flags & 4:
                    by_window[(at - origin) // 120_000_000].append(at - before)
            for index, gaps in sorted(by_window.items()):
                duration = min(120_000_000, arrivals[-1][0] - origin - index * 120_000_000)
                count = sum(gap >= 50_000 for gap in gaps)
                report.coverage[f"PC session {session} minutes {2*index}–{2*index+2} since first captured accepted armed input"] = (
                    f"{duration / 1e6:.1f}s covered, {len(gaps)} armed gaps, {count} ≥50 ms, "
                    f"max {max(gaps)/1000:.3f} ms, {stale[index]} PacketAge rejects")

    report.coverage["Android successful UDP submissions"] = len(sends)
    report.coverage["Android submissions matched to authenticated PC reads"] = len(sends.keys() & received.keys())
    report.coverage["PC accepted inputs"] = len(accepted)
    report.coverage["PC accepted armed inputs without captured pipe write"] = sum(
        bool(rx.flags & 4) and key not in bridge for key, rx in accepted.items())
    report.coverage["accepted PC packets matched to a backend submission"] = len(applied)
    report.coverage["touch publications"] = len(publications)
    report.coverage["touch publications matched to an armed UDP submission within 1 s"] = len(touched)
    report.coverage["touch publications matched through backend submission"] = len(applied_touches)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("traces", type=Path, nargs="+", help="One Android export and the receiver/host CSVs")
    parser.add_argument("--target-hz", type=int, choices=(60, 120, 240, 500, 90, 144, 165, 200),
                        help="Nominal rate of this single-rate capture, for short-gap counts (90/144/165/200 are historical)")
    args = parser.parse_args()
    try:
        analyze(args.traces, args.target_hz).print()
    except (OSError, ValueError, TypeError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
