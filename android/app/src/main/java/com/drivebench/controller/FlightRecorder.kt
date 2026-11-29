package com.drivebench.controller

import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicLongArray

internal enum class FlightKind {
    SESSION, CONTROL, LIFECYCLE, WIFI, INPUT_CAPTURE, INPUT_PUBLISHED, SENDER_WAKE,
    INPUT_PLAN, INPUT_SEND_START, INPUT_SEND_END, FEEDBACK_RECEIPT, FEEDBACK_VALIDATED,
    PROOF, RESUME_ELIGIBILITY, RESUME_UI, RESUME_REQUEST, PAUSE, RECOVERY, GAP, FAILURE
}
internal enum class FlightReason {
    NONE, START, END, ACCEPTED, REJECTED, EXPIRED, DUPLICATE, WRONG_EPOCH, INELIGIBLE,
    UNKNOWN_ECHO, FEEDBACK_STALE, RELEASE_NOT_ACKNOWLEDGED, NOT_READY, SESSION_CHANGED,
    TIMEOUT, CANCELLED, AUTHENTICATION, SOCKET, INPUT_DELAY, SENDER_LATE, FEEDBACK_GAP,
    STOP, SUSPEND, ARM, RECOVERED, FOCUS, BACKGROUND, FOREGROUND, GYRO, DISCONNECTING, ACTIVE
}

/** A failed one-shot claim drops a diagnostic sample. Readers never take ownership of a slot. */
internal class FlightRing(val capacity: Int) {
    init { require(capacity >= 2 && capacity and (capacity - 1) == 0) }
    private val stamps = AtomicLongArray(capacity)
    private val fields = LongArray(capacity * WIDTH)
    val attempts = AtomicLong()
    val overwritten = AtomicLong()
    val contended = AtomicLong()
    fun add(time: Long, kind: FlightKind, reason: FlightReason, session: Long, epoch: Long,
        input: Long, feedback: Long, a: Long, b: Long, c: Long, d: Long, flags: Int) {
        val ticket = attempts.incrementAndGet()
        val slot = ticket.toInt() and (capacity - 1)
        val prior = stamps.get(slot)
        if (prior < 0 || prior >= ticket || !stamps.compareAndSet(slot, prior, -ticket)) {
            contended.incrementAndGet()
            return
        }
        val i = slot * WIDTH
        fields[i] = ticket; fields[i + 1] = time
        fields[i + 2] = kind.ordinal.toLong(); fields[i + 3] = reason.ordinal.toLong()
        fields[i + 4] = session; fields[i + 5] = epoch
        fields[i + 6] = input; fields[i + 7] = feedback
        fields[i + 8] = a; fields[i + 9] = b; fields[i + 10] = c; fields[i + 11] = d
        fields[i + 12] = flags.toLong()
        stamps.set(slot, ticket)
        if (prior != 0L) overwritten.incrementAndGet()
    }
    data class Snapshot(val fields: LongArray, val rows: Int, val unavailable: Int)
    fun snapshot(limit: Int): Snapshot {
        val end = attempts.get()
        val count = minOf(end, capacity.toLong(), limit.toLong()).toInt()
        val copy = LongArray(count * WIDTH)
        var rows = 0
        for (ticket in end - count + 1..end) {
            val slot = ticket.toInt() and (capacity - 1)
            if (stamps.get(slot) != ticket) continue
            val from = slot * WIDTH
            fields.copyInto(copy, rows * WIDTH, from, from + WIDTH)
            // A successful no-op CAS supplies a full fence after the field copy.
            if (stamps.compareAndSet(slot, ticket, ticket)) rows++
        }
        return Snapshot(copy, rows, count - rows)
    }
    companion object { const val WIDTH = 13 }
}

internal class FlightRecorder(capacity: Int = 32768) {
    val events = FlightRing(capacity)
    val incidents = FlightRing(256)
    val incidentCount = AtomicLong()
    private val reasonCount = FlightReason.entries.size
    private val keys = FlightKind.entries.size * reasonCount
    private val first = AtomicLongArray(keys)
    private val last = AtomicLongArray(keys)
    private val counts = AtomicLongArray(keys)
    data class IncidentCount(val kind: FlightKind, val reason: FlightReason, val count: Long,
        val firstUs: Long, val lastUs: Long)
    fun counts(): List<IncidentCount> = (0 until keys).mapNotNull { i ->
        val count = counts.get(i)
        if (count == 0L) null else IncidentCount(FlightKind.entries[i / reasonCount],
            FlightReason.entries[i % reasonCount], count, first.get(i), last.get(i))
    }
    fun add(kind: FlightKind, at: Long, session: Long = 0, epoch: Long = 0, input: Long = 0,
        feedback: Long = 0, a: Long = 0, b: Long = 0, c: Long = 0, d: Long = 0, flags: Int = 0,
        reason: FlightReason = FlightReason.NONE, incident: Boolean = false) {
        events.add(at, kind, reason, session, epoch, input, feedback, a, b, c, d, flags)
        if (!incident) return
        val key = kind.ordinal * reasonCount + reason.ordinal
        incidentCount.incrementAndGet()
        counts.incrementAndGet(key)
        first.compareAndSet(key, 0L, at)
        val prior = last.getAndSet(key, at)
        if (prior == 0L || at - prior >= 2_000_000)
            incidents.add(at, kind, reason, session, epoch, input, feedback, a, b, c, d, flags)
    }
}
