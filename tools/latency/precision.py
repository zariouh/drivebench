"""DB-11 Phase 1/2 offline analysis. Python 3.10+, no ETL viewer or third-party modules."""
import argparse
import hashlib
import json
import csv
import io
import math
from bisect import bisect_left, bisect_right
from collections import Counter, defaultdict
from pathlib import Path
from statistics import median
from zipfile import ZipFile

from injection import Row, changes


class Clock:
    """PC minus elapsedRealtime in us. Intersect all causal cones, including future samples."""
    def __init__(self, exchanges, arrivals=(), ppm=500):
        self.rate = ppm / 1e6
        self.points = []
        constraints = []
        for a, b, c, d in exchanges:
            if not (0 < a <= d and 0 < b <= c):
                raise ValueError("Malformed clock exchange")
            constraints.extend([(b, a-b-2, math.inf), (c, -math.inf, d-c+2)])
            self.points.append((d-a-(c-b), (b+c)/2, (a-b+d-c)/2))
        if not self.points:
            raise ValueError("Missing raw sync observations")
        for sent, received in arrivals:
            constraints.append((sent, -math.inf, received-sent+2))
        self.times, self.left, self.right = [], [], []
        for t, lo, hi in sorted(constraints):
            self.times.append(t)
            self.left.append((lo, hi))
        self.right = self.left.copy()
        for lane, indices, step in ((self.left, range(1, len(self.times)), 1),
                                    (self.right, range(len(self.times)-2, -1, -1), -1)):
            for i in indices:
                l, h = lane[i]
                a, b = lane[i-step]
                uncertainty = abs(self.times[i]-self.times[i-step])*self.rate
                lane[i] = max(l, a-uncertainty), min(h, b+uncertainty)
                if lane[i][0] > lane[i][1]:
                    raise ValueError("Inconsistent clock constraints or mixed sessions")

    def bounds(self, t):
        i = bisect_right(self.times, t)
        lo, hi = -math.inf, math.inf
        for j, lane in ((i-1, self.left), (i, self.right)):
            if 0 <= j < len(lane):
                l, h = lane[j]
                u = abs(t-self.times[j])*self.rate
                lo, hi = max(lo, l-u), min(hi, h+u)
        if lo > hi:
            raise ValueError("Conflicting bounds")
        return lo, hi

    def describe(self):
        best = sorted(self.points)[:max(1, math.ceil(len(self.points)/10))]
        print("sync count, min RTT us, best decile n", len(self.points), best[0][0], len(best))
        if len(best) >= 3:
            x = sum(t for _, t, _ in best)/len(best)
            denom = sum((t-x)**2 for _, t, _ in best)
            if denom:
                slope = sum((t-x)*y for _, t, y in best)/denom
                print("low-delay midpoint drift ppm (sensitivity only, assumes stable asymmetry)", round(slope*1e6, 2))


class AffineClock:
    """Sensitivity only. Intersect half-planes for constant skew and offset, no symmetry assumption."""
    def __init__(self, exchanges, arrivals):
        self.origin = exchanges[0][1]
        a, b, c, d = exchanges[0]
        margin = d-a+abs(c-b)+10
        self.base = a-b
        vertices = [(-500, -margin), (500, -margin), (500, margin), (-500, margin)]
        constraints = [(q, v, sign) for a,b,c,d in exchanges
                       for q,v,sign in ((b,a-b-2,1),(c,d-c+2,-1))]
        constraints.extend((q, r-q+2, -1) for q,r in arrivals)
        for q, v, sign in constraints:
            x = (q-self.origin)/1e6
            edge = v-self.base
            result = []
            prior = vertices[-1]
            before = sign*(prior[0]*x+prior[1]-edge)
            for point in vertices:
                after = sign*(point[0]*x+point[1]-edge)
                if (after < 0) != (before < 0):
                    f = before/(before-after)
                    result.append(tuple(i+(j-i)*f for i,j in zip(prior,point)))
                if after >= 0:
                    result.append(point)
                prior, before = point, after
            if not result:
                raise ValueError("No constant skew fits the causal observations")
            vertices = result
        self.vertices = vertices

    def bounds(self, t):
        x = (t-self.origin)/1e6
        offsets = [s*x+b for s,b in self.vertices]
        return self.base+min(offsets), self.base+max(offsets)


def pacing(rows, sends):
    previous = None
    delays = []
    for session, seq, due, start, wake, returned, done in rows:
        send = sends.get((session,seq))
        if not send or send[8] != returned or done < returned:
            raise ValueError("Unmatched sender timing")
        if previous and previous[:2] == (session,seq-1) and due:
            late = (start-due)/1000
            gap = returned-previous[5]
            if gap >= 5000:
                delays.append((seq, gap, previous[6]-previous[5], round(wake-previous[6]-late, 2),
                               round(late, 2), send[7]-wake, returned-send[7]))
        previous = session,seq,due,start,wake,returned,done
    return delays


def duration_us(meta):
    return int(meta["db11-duration"][0][0]) if meta.get("db11-duration") else 15000000


def presentation(meta, etw, workers, rows, tail):
    symbols = {int(i): name for i, name in meta["db11-symbol"]}
    active = int(meta["db11-window"][0][1]) if meta["db11-window"] else 0
    def relative(t):
        return t-active if active else None
    print("Preview mode", meta["db11-preview"] or "unknown")
    scopes = [(role, *map(int, fields)) for role, *fields in meta["db11-alloc"]
              if workers.get(int(fields[0])) == "wpf" and active and
              active <= int(fields[1]) <= int(fields[2]) <= active+duration_us(meta)]
    if scopes:
        # A cumulative thread counter includes deferred work between timer callbacks.
        stamps = sorted((end, total) for _, _, _, end, _, total in scopes)
        print("WPF sampled span us, cumulative byte delta", stamps[-1][0]-stamps[0][0],
              stamps[-1][1]-stamps[0][1])
        print("WPF scope calls", Counter(s[0] for s in scopes))
    ticks = Counter()
    admission = []
    for t, kind, x, tid, z in etw:
        if kind == 15 and active and active <= t < active+duration_us(meta):
            roles = tuple(sorted(role for role, thread, start, end, *_ in scopes
                                 if thread == tid and start <= t <= end))
            ticks[symbols.get(x, "unknown"), roles or ("between scopes",)] += 1
        if kind == 9 and workers.get(tid) == "udp-admission":
            admission.append((t, symbols.get(z, "unresolved")))
    print("WPF allocation tick counts by sampled type and overlapping scopes (not bytes)",
          sum(ticks.values()), ticks.most_common(24))
    print("Admission JIT starts (relative us, method)", [(relative(t), name) for t,name in admission[:48]])
    initial = [r for tag,r in rows if tag == "Receiver"][:2]
    if len(initial) == 2:
        one,two = initial
        print("Initial RX to next processing entry us, first queue/gate/decode/admit us",
              two.b-one.a, one.b-one.a, one.c-one.b, one.d-one.c, one.e-one.d)
        print("Startup admission JIT starts relative to first RX us",
              [(t-one.a,name) for t,name in admission if one.a <= t <= two.b][:48])
    first = next((r for tag,r in rows if tag == "DigitalUpdate" and r.d), None)
    if first:
        rx = next((r for tag,r in rows if tag == "Receiver" and
                   (r.session,r.seq) == (first.session, first.seq)), None)
        if rx:
            print("First cancellation seq, RX to admission us, nearby JIT starts relative to RX us",
                  first.seq, rx.e-rx.a, [(t-rx.a,name) for t,name in admission if rx.a <= t <= rx.e+3000])
    drops = [r for tag,r in rows if tag == "IngressDrop"]
    drops.extend(r for tag,r,_ in tail if tag == "IngressDrop")
    print("Ingress drops (unverified seq, relative us, queued, ordinal)",
          [(r.seq,relative(r.a),r.b-r.c,r.d) for r in drops[:64]])


def attribution(meta, etw, workers):
    allocations = [(role,*map(int, fields)) for role,*fields in meta["db11-alloc"]]
    totals = Counter()
    for role, tid, start, end, size, cumulative in allocations:
        totals[role] += size
    print("scoped bytes (not process totals)", totals, meta["db11-alloc-coverage"])
    print("ETW lanes pre/CLR/UDP/interrupt/early/late attempted/saved",
          [v[2:] for v in etw if v[1] == -3])
    heaps = [tuple(map(int, v)) for v in meta["db11-heap"]]
    print("heap observations (us/index/gen/heap/nonfragmented/allocated)", heaps)
    suspended, gc = {}, {}
    for t, kind, pid, arg, detail in etw:
        if kind == 7:
            suspended[pid] = t, arg
            gc.pop(pid, None)
        elif kind == 14 and pid in suspended:
            gc[pid] = arg, detail >> 16, detail & 65535
        elif kind == 8 and pid in suspended:
            a, tid = suspended.pop(pid)
            overlap = {role for role, thread, start, end, *_ in allocations
                       if tid == thread and start <= a <= end}
            recent = Counter()
            for role, thread, start, end, size, _ in allocations:
                if a-100000 <= end <= a:
                    recent[role] += size
            print("suspension start/end/us, pid/tid, worker, scopes, GC index/gen/reason, preceding 100ms bytes",
                  a, t, t-a, pid, tid, workers.get(tid), sorted(overlap), gc.get(pid), recent.most_common(5))


def verified_member(bundle, role):
    candidates = [name for name in bundle.namelist() if name.startswith("drivebench-latency-"+role+"-")]
    files = [n for n in candidates if n.endswith(".csv")]
    if not files:
        files = [n for n in candidates if n.endswith(".handoff.partial")]
    if not files:
        files = [n for n in candidates if n.endswith(".csv.partial")]
    if len(files) != 1:
        raise ValueError(f"Expected one {role} recording, got {len(files)}")
    name = files[0]
    data = bundle.read(name)
    if "integrity.json" in bundle.namelist():
        entry, = [e for e in json.loads(bundle.read("integrity.json")) if e["file"] == name]
        if entry["bytes"] != len(data) or entry["sha256"].lower() != hashlib.sha256(data).hexdigest():
            raise ValueError("Recording integrity mismatch")
    if name.endswith(".partial"):
        print("WARNING: recovered partial prefix only", name)
        # An incomplete final line is not an observation. Keep omissions explicitly unknown.
        data = data[:data.rfind(b"\n")+1]
    return read_windows(io.StringIO(data.decode("utf-8-sig")), role, partial=name.endswith(".partial"))


def read_windows(stream, role, partial=False):
    reader = csv.reader(stream)
    if next(reader) != ["drivebench-latency-minimal-v1", role]:
        raise ValueError("Wrong CSV role")
    rows, tail, metadata = [], [], defaultdict(list)
    for line in reader:
        if not line:
            continue
        tag, *v = line
        if tag in ("db11", "db11-tail"):
            stage, session, seq, pipe, *data = v
            r = Row(int(session), int(seq), pipe, *map(int, data[:8]))
            if tag == "db11":
                rows.append((stage, r))
            else:
                tail.append((stage, r, int(data[8])))
        elif tag.startswith("db11-") or tag in ("worker", "process"):
            metadata[tag].append(v)
    if metadata["db11-policy"] != [["B", "immediate"]]:
        raise ValueError("Expected immediate Candidate B")
    for tag, lane in (("db11-coverage", rows), ("db11-tail-coverage", tail)):
        if partial and (not metadata[tag] or metadata[tag][0][0] == "-1"):
            print(role, tag, "intact rows", len(lane), "omissions unknown")
            continue
        if len(metadata[tag]) != 1:
            raise ValueError(f"Missing {tag}")
        total, saved = map(int, metadata[tag][0])
        if saved != len(lane) or saved > total:
            raise ValueError("Incomplete file")
        print(role, tag, "attempted/saved/omitted", total, saved, total-saved)
    if metadata["db11-cpu"]:
        cpu, wall = map(int, metadata["db11-cpu"][0])
        print(role, "mean CPU % of one logical processor incl idle", round(100*cpu/wall, 2) if wall else None)
    for tag in ("db11-window", "db11-cpu"):
        print(role, tag, metadata[tag])
    return rows, tail, metadata


def sender_summary(pace, cpu):
    # Sequence holes can hide omitted sends. Never bridge them for cadence.
    pairs = [(a, b) for a, b in zip(pace, pace[1:])
             if b[:2] == (a[0], a[1]+1) and b[5] > a[5]]
    def distribution(v):
        v = sorted(v)
        return (len(v), median(v), v[math.ceil(.95*len(v))-1],
                v[math.ceil(.99*len(v))-1], v[-1]) if v else None
    gaps = [b[5]-a[5] for a, b in pairs]
    if gaps:
        print("Recorded socket returns Hz", round(1e6*len(gaps)/sum(gaps), 2),
              "gap us n/median/p95/p99/max", distribution(gaps),
              "absolute deviation from 500 Hz (500 Hz tests only)", distribution(abs(g-2000) for g in gaps),
              "effective wake lateness us", distribution((b[3]-b[2])/1000 for _, b in pairs if b[2]))
    samples = [(b[2]-a[2], b[3]-a[3]) for a, b in zip(cpu, cpu[1:])
               if a[0] == b[0] and b[2] > a[2] and b[3] >= a[3] > 0]
    if samples:
        print("Sampled sender thread CPU % of one core",
              round(sum(c for _, c in samples)/sum(t for t, _ in samples)/10, 3))


def android(stream):
    pubs, sends, coverage = {}, {}, {}
    pace, cpu = [], []
    for line in csv.reader(stream):
        if not line:
            continue
        tag, *v = line
        if tag == "db11-coverage":
            coverage[v[0]] = tuple(map(int, v[1:]))
        elif tag == "db11-sender":
            print("Android sender", *v)
        elif tag == "db11-sender-cpu":
            cpu.append(tuple(map(int, v)))
        elif tag == "db11-pace":
            pace.append(tuple(map(int, v)))
        elif tag in ("db11-pub", "db11-send"):
            row = tuple(map(int, v))
            lane = pubs if tag == "db11-pub" else sends
            if len(row) != (15 if lane is pubs else 10) or row[:2] in lane:
                raise ValueError("Ambiguous Android identity or schema")
            lane[row[:2]] = row
    for name, lane in (("db11-pub", pubs), ("db11-send", sends)):
        total, saved = coverage[name]
        if saved != len(lane) or total < saved:
            raise ValueError("Partial Android file")
        print(name, "attempted/saved/omitted", total, saved, total-saved)
    if pace:
        if coverage["db11-pace"][1] != len(pace):
            raise ValueError("Partial pacing lane")
        if cpu and coverage["db11-sender-cpu"][1] != len(cpu):
            raise ValueError("Partial CPU lane")
        sender_summary(pace, cpu)
        print("sender us (seq/gap/prior post-send/remaining wait estimate/lateness/wake to call/socket)",
              coverage["db11-pace"], pacing(pace,sends)[:40])
    return pubs, sends


def axes(p):
    return p[4], (p[5]+128)//257, (p[6]+128)//257


def timing(m, counts, clock, p, send, rx, done, phone):
    _, _, _, _, selected, start, encoded, call, returned, before_read = send
    _, stamp, visible, published, _, _, _, callback, event, low, high, quantum, history, create, created = p
    if not (0 < stamp <= create <= created <= visible <= published and
            0 < before_read <= selected <= start <= encoded <= call <= returned):
        counts["missing or unordered brackets"] += 1
        return
    m["snapshot construction"].append(created-create)
    m["publication bracket"].append(published-visible)
    m["selection bracket"].append(selected-before_read)
    m["published to selected lower"].append(max(0, before_read-published-1))
    m["published to selected upper"].append(selected-visible+1)
    m["selected to encoding"].append(start-selected)
    m["encode incl retries"].append(encoded-start)
    m["encoded to socket"].append(call-encoded)
    m["socket call duration (overlaps transport)"].append(returned-call)
    l, h = clock.bounds(call)
    m["socket entry to ReceiveFrom lower"].append(max(0, rx.a-call-h-2))
    m["socket entry to ReceiveFrom upper"].append(rx.a-call-l+2)
    if not callback or phone.d:
        counts["no direct Touch callback"] += 1
        return
    lo, hi = (event+low)/1000, min(callback, event+high+quantum)/1000
    if not (0 < lo <= hi <= callback/1000 <= create+1 and low <= high and quantum in (1, 1000000)):
        counts["invalid event clock"] += 1
        return
    counts[f"timestamp quantum ns {quantum}"] += 1
    counts["batched history samples"] += history
    # Same elapsedRealtime domain. Keep the phone's contribution paired per
    # verified change, independent of any PC clock or path symmetry assumption.
    m["Touch to socket entry lower"].append(max(0, call-hi-1))
    m["Touch to socket entry upper"].append(call-lo+1)
    m["delivery lower"].append(callback/1000-hi)
    m["delivery upper"].append(callback/1000-lo)
    m["callback to construction"].append(create-callback/1000)
    m["callback to published"].append(published-callback/1000)
    if phone.c > 1:
        m["event midpoint minus safety stamp"].append((lo+hi)/2-phone.c)
    lower = max(0, done-hi-clock.bounds(hi)[1]-2)
    upper = done-lo-clock.bounds(lo)[0]+2
    if upper < lower:
        raise ValueError("Noncausal event")
    for name, value in (("lower", lower), ("midpoint estimate", (lower+upper)/2),
                        ("upper", upper), ("asymmetry + timestamp half-width", (upper-lower)/2)):
        m["Touch to match "+name].append(value)


def publication_origins(pubs):
    # A later callback or fallback can republish the same quantized state before selection.
    by_key, first = {}, None
    previous = None
    for key, pub in pubs.items():
        if not previous or pub[0] != previous[0]+1 or axes(pub) != axes(previous):
            first = pub
        by_key[key] = first
        previous = pub
    return by_key


def measure(rx, host, pubs, sends, clock):
    m, counts = defaultdict(list), Counter()
    origins, accepted = changes(rx, counts)
    reads = {(r.pipe, r.seq): r for tag, r in host if tag == "HostRead" and r.flags & 1}
    bridges = {(r.pipe, r.a): r for tag, r in rx if tag == "Bridge"}
    if not reads.keys() & bridges.keys():
        raise ValueError("Host pipe mismatch")
    counts["accepted without bridge"] = len(accepted - {b[:2] for b in bridges.values()})
    counts["bridge without accepted read"] = len(bridges.keys()-reads.keys())
    used = {s[2:4] for s in sends.values()}
    counts["publication without recorded send (overwrite or missing)"] = len(pubs.keys()-used)
    counts["send without accepted armed RX"] = len(sends.keys()-accepted)
    digital = {r[:2]: r for tag, r in rx if tag == "DigitalUpdate"}
    publication = publication_origins(pubs)
    first_send = {}
    for key, s in sends.items():
        first_send.setdefault(s[2:4], key)
    prior = submit = fresh = None
    seen = set()
    for tag, r in host:
        if tag == "HostSubmit":
            submit = r
        if tag != "HostCompleted":
            continue
        if not submit or submit[1:4] != r[1:4]:
            raise ValueError("Unpaired completion")
        key = r.pipe, r.seq
        if r.flags & 15 != 1:
            fresh = None
        elif r.seq and (fresh is None or key != fresh[:2]):
            if fresh is not None:
                delta = r.c - fresh[2]
                m["fresh completion gap"].append(delta)
                for ms in (5, 10, 20):
                    counts[f"fresh gaps > {ms}ms"] += int(delta > ms*1000)
            fresh = (*key, r.c)
        if r.flags != 1281 or not submit.b:
            counts[f"excluded state/verification {r.flags}"] += 1
            prior = None
            continue
        prev, prior = prior, submit
        if not prev or prev.session != submit.session:
            continue
        counts["verified digital edges"] += (prev.f ^ submit.f).bit_count()
        if prev.f != submit.f and key in bridges and (edge := digital.get(bridges[key][:2])):
            rising = submit.f & ~prev.f & (edge.e | edge.c)
            falling = prev.f & ~submit.f & edge.d
            if rising or falling:
                counts["direct digital edge matches"] += (rising | falling).bit_count()
                m["digital matched admission to verification"].append(r.c-edge.a)
        if prev[5:8] == submit[5:8]:
            counts["repeated verified analog"] += 1
            continue
        if key not in reads or key not in bridges or bridges[key][:2] not in origins:
            counts["unlinked changed output"] += 1
            continue
        bridge, read = bridges[key], reads[key]
        phone, first, _ = origins[bridge[:2]]
        if phone[7:10] != submit[5:8]:
            counts["axis mismatch"] += 1
            continue
        if phone[:2] in seen:
            counts["reused origin"] += 1
            continue
        seen.add(phone[:2])
        counts["verified changed tuple"] += 1
        for i, axis in enumerate(("steering", "brake", "throttle")):
            if prev[i+5] != submit[i+5]:
                counts[axis+" changed"] += 1
        for name, value in (("first RX to match", r.c-first.a), ("receive to admission", first.e-first.a),
                            ("origin admission to chosen write", bridge.b-first.e), ("write start to read", read.a-bridge.b),
                            ("read to selection", r.d-read.a), ("selection to submit", r.a-r.d),
                            ("submission", r.b-r.a), ("return to readback", submit.b-r.b), ("readback", r.c-submit.b)):
            m[name].append(value)
        if r.f:
            m["eligibility to selection (overlaps read)"].append(r.d-r.f)
        m["read processing (overlaps selection)"].append(read.c-read.a)
        m["pipe write bracket (overlaps read)"].append(bridge.c-bridge.b)
        m["ingress queue"].append(first.b-first.a)
        m["admission gate"].append(first.c-first.b)
        m["authentication/decode"].append(first.d-first.c)
        m["decoded to admitted"].append(first.e-first.d)
        send = sends.get(phone[:2])
        if not send or send[4] != phone.a or send[3] != phone.b:
            counts["no matching first send"] += 1
            continue
        p = pubs.get(send[2:4])
        if not p or axes(p) != phone[7:10]:
            counts["no matching publication"] += 1
            continue
        if first_send[send[2:4]] != phone[:2]:
            counts["earlier send of publication"] += 1
            continue
        original = publication[send[2:4]]
        if original != p:
            counts["republished before first send"] += 1
            # Only backtrack within the interval after the preceding observed packet.
            previous = sends.get((phone.session, phone.seq-1))
            if not previous or original[2] <= previous[4]:
                counts["uncertain overwritten origin"] += 1
                continue
            p = original
        timing(m, counts, clock, p, send, first, r.c, phone)
    counts["changes without verified tuple"] = counts["analog changes"]-counts["verified changed tuple"]
    return m, counts


def incidents(rows, tail):
    previous = {}
    for tag, r, before in [(t, v, None) for t, v in rows] + tail:
        if tag == "Receiver" and r.flags & 5 == 5:
            last = previous.get(tag) if before is None else before
            if last and r.a-last >= 5000:
                yield "ReceiveFrom", r.seq, last, r.a
            if r.d-r.c >= 2000:
                yield "decode", r.seq, r.c, r.d
            if r.c-r.b >= 2000:
                yield "gate", r.seq, r.b, r.c
            previous[tag] = r.a
        elif tag == "HostRead" and r.c-r.a >= 2000:
            yield "reader", r.seq, r.a, r.c
        elif tag == "HostCompleted" and r.flags & 15 == 1:
            last = previous.get(tag) if before is None else before
            if last and r.c-last >= 5000:
                yield "completion", r.seq, last, r.c
            if r.f and r.d-r.f >= 2000:
                yield "selection", r.seq, r.f, r.d
            if r.b-r.a >= 2000:
                yield "submit", r.seq, r.a, r.b
            previous[tag] = r.c
        elif tag in ("Receiver", "HostCompleted"):
            previous.pop(tag, None)


def scheduler_intervals(etw, worker, active=0, minimum=500):
    # ThreadState.Ready at switch-out already means runnable. For a blocked
    # waiter only an observed ReadyThread can bound its ready-to-running wait.
    off, ready, intervals = {}, {}, []
    roles = ("unknown","idle","untracked","wpf","udp-ingress","udp-admission",
             "ipc-writer","udp-feedback","reserved","ipc-reader","controller-output","gc-event-thread")
    lanes = [x for x in etw if x[1] == -3 and x[2] in (4,5)]
    truncated = any(x[3] > x[4] for x in lanes)
    for t, kind, tid, cpu, detail in etw:
        if tid not in worker:
            continue
        if kind == 1:
            off[tid] = (t, cpu, detail)
            ready.pop(tid, None)
        elif kind == 3 and tid in off:
            ready[tid] = t
        elif kind == 2 and tid in off:
            start, oldcpu, why = off.pop(tid)
            # Older captures can bridge missing scheduler lanes with unrelated events.
            if t-start < minimum or (truncated and active and start < active+8000000 <= t):
                continue
            runnable = start if why >> 8 == 1 else ready.get(tid)
            who = detail & 15
            successor = None if not who or who >= len(roles) else (
                roles[who], (detail >> 10) & 63, (detail >> 4) & 63, detail >> 16)
            intervals.append((start,t,worker[tid],oldcpu,cpu,why >> 8,why & 255,
                              t-runnable if runnable is not None else None,successor))
    return intervals


def wake_samples(ipc):
    # Only requests inside a completed wait. A preceding pending signal or
    # multiple producers makes this a proxy, not proof of causality.
    requests = sorted(a for a, _, k, *_ in ipc if k in ("release", "set"))
    for a, b, k, *_ in ipc:
        if k != "signaled":
            continue
        i = bisect_left(requests, a)
        if i < len(requests) and requests[i] <= b:
            yield b-requests[i], bisect_right(requests, b)-i


def gc_brackets(etw):
    pending = {}
    for t, kind, pid, tid, _ in etw:
        if kind == 7:
            pending[pid] = {7:t}
        elif pid in pending and kind in (16, 12, 13, 17, 8):
            marks = pending[pid]
            if kind in marks:
                pending.pop(pid)  # nested or incomplete
                continue
            marks[kind] = t
            if kind == 12:
                marks["tid"] = tid
            if kind == 8:
                pending.pop(pid)
                if 12 in marks and 13 in marks and marks[12] <= marks[13]:
                    yield pid, marks


def comparison(meta, etw, ipc, intervals, active, windows):
    phases = {int(i):tuple(map(int, row)) for i,*row in meta["db11-phase"]}
    print("Writer mode", meta["db11-wake"] or "unknown",
          "switch-outs/ready/yield before filtering", [v[2:] for v in etw if v[1] == -4])
    print("Private mapped bytes by lane (zero means managed fallback)",meta["db11-buffer"])
    print("Recorder brackets (stage/start/end/setup or ETW bytes/G0/G1/G2/pause us)", meta["db11-cost"])
    print("DB11 setup thread bytes", meta["db11-prepared"], "process checkpoints", phases)
    for i, label in enumerate(("startup after trace setup", "first accept to driving", "driving")):
        if i in phases and i+1 in phases:
            wall, size, cpu, g0 = (b-a for a,b in zip(phases[i], phases[i+1]))
            if wall > 0:
                print(label, "us/approx bytes/CPU % one core/Gen0 count delta",
                      wall, size, round(100*cpu/wall,2), g0)
    print("GC index/promoted bytes/pause us/concurrent/compacted", meta["db11-gc"])
    print("Heap index/generation/nonfragmented bytes before and after", meta["db11-generation"])
    for pid, marks in gc_brackets(etw):
        a, b, tid = marks[12], marks[13], marks["tid"]
        off = scheduler_intervals(etw, {tid:"gc"}, active, 0)
        overlap = [(min(y,b)-max(x,a),state,reason,ready)
                   for x,y,_,_,_,state,reason,ready,_ in off if x < b and y > a]
        print("GC pid/tid, suspend handshake/GC wall/restart/total us, observed GC thread off CPU"
              " (overlap us/state/reason/full ready us)", pid, tid,
              marks[16]-marks[7] if 16 in marks else None, b-a,
              marks[8]-marks[17] if 17 in marks else None, marks[8]-marks[7], overlap[:16])
    samples = list(wake_samples(ipc))
    def stats(values):
        v = sorted(values)
        return (len(v), median(v), v[math.ceil(.99*len(v))-1], v[-1]) if v else None
    print("Request to signaled wait return us (first in wait, n/median/p99/max)",
          stats(d for d,_ in samples), "multiple requests", sum(n>1 for _,n in samples),
          "all signaled waits", sum(k=="signaled" for _,_,k,*_ in ipc))
    print("Writer ready us for retained off-CPU intervals >=500us (late ordinary waits filtered in extended captures) (n/median/p99/max)",
          stats(v[7] for v in intervals if v[2]=="ipc-writer" and v[7] is not None))
    print("Wake call us (n/median/p99/max)", stats(b-a for a,b,k,*_ in ipc if k in ("release","set")))
    waits = [(a,b) for a,b,k,*_ in ipc if k in ("signaled","timeout")]
    yields = [(a,b) for a,b,w,_,_,state,reason,*_ in intervals
              if w=="ipc-writer" and state==1 and reason==33]
    print("Writer ready yields >=500us / inside wait / overlapping fresh gap", len(yields),
          sum(any(x<=a and b<=y for x,y in waits) for a,b in yields),
          sum(any(k=="completion" and a<y and b>x for k,_,x,y in windows) for a,b in yields))
    if active:
        end = min(active+duration_us(meta), int(meta["db11-window"][0][2]))
        print("Active window fresh gaps >=5ms (n/median/p99/max us)",
              stats(b-a for k,_,a,b in windows if k=="completion" and active<=a<b<=end))


def reception_bursts(rows):
    # Packet timestamps are pre-send stamps. Never bridge a missing sequence or a session.
    phone = {r[:2]:r.a for tag,r in rows if tag == "Phone"}
    rx = {r[:2]:r.a for tag,r in rows if tag == "Receiver" and r.flags & 5 == 5}
    for (session, seq), at in rx.items():
        before = session, seq-1
        if before not in rx or at-rx[before] < 5000 or before not in phone or (session,seq) not in phone:
            continue
        last = seq
        while (session,last+1) in rx and (session,last+1) in phone and (
                0 <= rx[session,last+1]-rx[session,last] < 1000):
            last += 1
        yield (seq, at-rx[before], phone[session,seq]-phone[before], last-seq+1,
               rx[session,last]-at, phone[session,last]-phone[session,seq])


def backend_parts(submit, done):
    # Both G fields are zero on previous builds and simulated backends.
    if (submit[1:4] != done[1:4] or not submit.g or not done.g or
            not done.a <= submit.g <= done.g <= done.b <= submit.b <= done.c):
        return None
    return (submit.g-done.a, done.g-submit.g, done.b-done.g,
            submit.b-done.b, done.c-submit.b)


def filtered_switch_windows(intervals, active):
    # Retention.cs stores a count on the NEXT retained switch-in. It belongs
    # between the previous switch-in and this switch-out, never to the wait itself.
    # After 8 s the counter can include ordinary long waits as well.
    prior = {}
    for start, end, role, *_, successor in intervals:
        left = prior.get(role)
        prior[role] = end
        if (active and left is not None and active <= left < start < active+8_000_000
                and successor and successor[3]):
            yield left, start, successor[3]


def backend_report(host, etw, workers, active):
    output = {t:role for t,role in workers.items() if role == "controller-output"}
    off = scheduler_intervals(etw,output,active,0)
    samples, slow = [], []
    # Never mix processes or bridge a dropped scheduler lane.
    windows = (list(filtered_switch_windows(off, active)) if len(output) == 1 and
               not any(k == -3 and lane == 4 and total > saved
                       for _,k,lane,total,saved in etw) else [])
    context = []
    for rows in (host[0], [(tag,r) for tag,r,_ in host[1]]):
        pending = None
        for tag,r in rows:
            if tag == "HostSubmit":
                pending = r
            if tag != "HostCompleted" or pending is None:
                continue
            sub, pending = pending, None
            if sub[1:4] != r[1:4] or r.flags & 15 != 1:
                continue
            parts = backend_parts(sub,r)
            if parts and rows is host[0]:
                samples.append(parts)
            if r.b-r.a >= 2000:
                # Preserve observed intervals. Absence of retained switches cannot imply continuous execution.
                overlap = [(x-r.a,y-r.a,state,reason,ready) for x,y,_,_,_,state,reason,ready,_ in off
                           if x < r.b and y > r.a]
                slow.append((r.seq,r.a,r.b-r.a,parts,overlap[:12]))
                if parts:
                    for left, right, count in windows:
                        if left < r.g and right > sub.g:
                            context.append((r.seq, left-sub.g, right-sub.g, count))
    if samples:
        print("Armed backend prefix n, median/p99/max us",len(samples))
        for label,col in zip(("Host prepare","ViGEm SubmitReport wall","post-call","pre-readback","XInput observation"),zip(*samples)):
            print(label,median(col),sorted(col)[math.ceil(.99*len(col))-1],max(col))
    else:
        print("No paired ViGEm call stamps available")
    if context:
        print("Early filtered output waits <250us, enclosing or overlapping window only "
              "(seq, window start/end relative to driver entry us, count capped at 32767)", context[:32])
    print("Slow submission seq/start/total us/parts/observed output off-CPU relative us",slow[:32])


def interruptions(receiver, host):
    rows, tail, meta = receiver
    other, reserve, hm = host
    worker = {int(t): name for m in (meta, hm) for name, t in m["worker"]}
    etw = sorted(tuple(map(int, v)) for v in meta["db11-etw"])
    attribution(meta,etw,worker)
    presentation(meta,etw,worker,rows,tail)
    udp_lane = [v for v in etw if v[1:3] == (-3, 2)]
    times = [v[0] for v in etw]
    udp = [t for t, kind, *_ in etw if kind == 4]
    print("helper CPU ms to finalization", [v[2] for v in etw if v[1] == -2])
    if meta.get("db11-duration"):
        print("Extra short blocked pairs shed under pressure", [v[3] for v in etw if v[1] == -2])
    ends = [v for v in etw if v[1] == -1]
    starts = [v for v in etw if v[1] == 0]
    print("ETW start/runtime/pids, end/lost/total/saved, UDP count", starts, ends, len(udp))
    runtime = [[tuple(map(int, v)) for v in m["db11-runtime"]] for m in (meta, hm)]
    active = int(meta["db11-window"][0][1]) if meta["db11-window"] else 0
    backend_report(host,etw,worker,active)
    calls = {r.c: (r.a, r.b) for tag, r in rows if tag == "ReceiveGap"}
    operations = [(tag, r.a, r.b if tag == "UsbCheck" else r.d) for tag, r in rows
                  if tag in ("UsbCheck", "ClockExchange")]
    windows = sorted([*incidents(rows, tail), *incidents(other, reserve)], key=lambda v: v[2])
    print("incident counts", Counter(x[0] for x in windows))
    print("RX bursts in prefix (seq/RX gap/phone gap/count/RX span/phone span us)",
          list(reception_bursts(rows))[:60])
    intervals = scheduler_intervals(etw, worker, active)
    ipc = sorted((int(a),int(b),kind,int(seq),int(detail))
                 for kind,a,b,seq,detail in meta["db11-ipc"])
    comparison(meta, etw, ipc, intervals, active, windows)
    print("IPC attempted/saved", meta["db11-ipc-coverage"])
    print("Writer ready delays >=500 us (out, in, worker, CPUs, state, reason, ready us, successor)",
          sorted((x for x in intervals if x[2] == "ipc-writer" and (x[7] or 0) >= 500),
                 key=lambda x: -x[7])[:10])
    symbols = {int(i): name for i,name in meta["db11-symbol"]}
    for label, seq, a, b in windows[:60]:
        print(label, seq, "QPC us", a, b, "duration", b-a, "relative us", a-active if active else None)
        print(" overlapping operations", [(name, start, end-start) for name, start, end in operations
                                            if end >= a and start <= b][:6])
        for role, points in zip(("receiver", "host"), runtime):
            prior = [x for x in points if x[-1] <= a]
            after = [x for x in points if x[0] >= b]
            if prior and after:
                first, last = prior[-1], after[0]
                print(" ", role, "counter bracket + deltas (pause us/gen0/1/2/contentions/JIT count/us)",
                      first[0], last[-1], [y-x for x, y in zip(first[1:-1], last[1:-1])])
        if label == "ReceiveFrom":
            print(" previous ReceiveFrom completion and next call start", calls.get(b, "not observed"))
        if ipc:
            nearby = [(kind, start-a, end-a, net, detail) for start,end,kind,net,detail in ipc
                      if start <= b and end >= a]
            print(" IPC kind/start/end relative us/network/timeout ms or selected frame", nearby[:32])
        if not etw:
            continue
        if label == "ReceiveFrom":
            i, j = bisect_right(udp, a), bisect_left(udp, b)
            reliable = (calls.get(b, (None,))[0] == a and starts and ends and starts[0][0] <= a < b <= ends[0][0] and
                        ends[0][2] == 0 and (udp_lane[0][3] == udp_lane[0][4] if udp_lane else ends[0][3] == ends[0][4]) and i and j < len(udp)
                        and a-udp[i-1] < 10000 and udp[j]-b < 10000)
            if reliable and j-i >= 2:
                print(" Windows UDP delivery observed during ingress gap (port match, no sequence attribution)")
            elif reliable and i == j:
                print(" no matching UDP indication in gap, upstream or kernel delay possible")
            print(" UDP events strictly inside", j-i, "relative us", [t-a for t in udp[i:j]][:16],
                  "bracketed" if reliable else "coverage uncertain")
        print(" off CPU (out/in/worker/cpus/state/reason/ready us/successor)",
              sorted((v for v in intervals if v[0] <= b and v[1] >= a),
                     key=lambda v: -(min(v[1], b)-max(v[0], a)))[:12])
        # Include intervals spanning the whole gap even when their end is outside it.
        overlap = []
        for t, kind, x, y, z in etw:
            if kind in (5, 6) and t >= a and t-y <= b:
                overlap.append(("ISR" if kind == 5 else "DPC", t, x, y))
        print(" interrupts >=100us (type/end/cpu/us)", sorted(overlap, key=lambda v: -v[-1])[:8])
        print(" overlapping JIT starts (us from gap start, worker, method)",
              [(t-a,worker.get(y,y),symbols.get(z,"unresolved")) for t,k,x,y,z in
               etw[bisect_left(times,a):bisect_right(times,b)] if k == 9][:16])
        print(" runtime events (7 suspend/8 restart/9 JIT/10-11 contention/12-13 GC)",
              [v for v in etw[bisect_left(times, a-2000):bisect_right(times, b+2000)] if v[1] >= 7][:16])


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("zip", type=Path)
    parser.add_argument("android", type=Path, nargs="?")
    args = parser.parse_args()
    with ZipFile(args.zip) as z:
        receiver, host = verified_member(z, "receiver"), verified_member(z, "host")
    interruptions(receiver, host)
    if not args.android:
        return
    with args.android.open(encoding="utf-8-sig") as f:
        pubs, sends = android(f)
    rx, tail, _ = receiver
    sessions = {r.session for tag, r in rx if tag == "Receiver" and r.flags & 5 == 5}
    if len(sessions) != 1 or not sessions.intersection(s[0] for s in sends):
        raise ValueError("Require one matching driving session")
    exchanges = [r[3:7] for tag, r in rx + [(t, r) for t, r, _ in tail]
                 if tag == "ClockExchange" and r.session in sessions]
    arrivals = [(sends[r[:2]][7], r.a) for tag, r in rx
                if tag == "Receiver" and r.session in sessions and r[:2] in sends and r.flags & 1]
    clock = Clock(exchanges, arrivals)
    clock.describe()
    m, counts = measure(rx, host[0], pubs, sends, clock)
    try:
        fit = AffineClock(exchanges, arrivals)
    except ValueError as error:
        print(error)
    else:
        slopes = [s for s,b in fit.vertices]
        sensitivity, _ = measure(rx, host[0], pubs, sends, fit)
        print("conditional constant-skew range ppm, median bounds us (sensitivity only)",
              min(slopes), max(slopes), [median(sensitivity["Touch to match "+key])
              for key in ("lower","upper") if sensitivity["Touch to match "+key]])
    print("prefix only, selected tail excluded", counts)
    print("us | n median p95 p99 max | midpoint assumes symmetric uncertainty, drift bound 500 ppm")
    for name, values in sorted(m.items()):
        v = sorted(values)
        print(name, len(v), *(round(x, 2) for x in
              (median(v), v[math.ceil(.95*len(v))-1], v[math.ceil(.99*len(v))-1], v[-1])))


if __name__ == "__main__":
    main()
