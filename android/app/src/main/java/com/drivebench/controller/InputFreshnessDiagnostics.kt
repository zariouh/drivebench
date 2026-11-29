package com.drivebench.controller

import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLongArray
import java.util.concurrent.atomic.AtomicReferenceArray

internal enum class FreshnessReason { SNAPSHOT_AGE, ARM_GENERATION, TOUCH_EVENT_AGE, GYRO_SAMPLE }
internal enum class FreshnessMark(val fields: String) {
    TOUCH("eventUptimeMs ageMs action positionFresh"),
    GYRO_CALLBACK("sensorUs"),
    GYRO_QUEUED("sensorUs"),
    GYRO_DELIVERY("sensorUs eligible requestUs"),
    FALLBACK_QUEUED("dueUptimeMs"),
    FALLBACK_ENTER("dueUptimeMs entryUptimeMs remainingMs"),
    PUBLISH_START("publicationId source mode"),
    PUBLISH_VISIBLE("publicationId producedUs snapshotGen snapshotEpoch disabled"),
    PUBLISH_END("publicationId published"),
    SENDER("lastSeq basisUs wakeLateUs publicationId producedUs generation submitReturnUs")
}

/** Single writer per lane. Readers take a bounded, best-effort copy of completed slots. */
internal class FreshnessLane(private val capacity: Int) {
    private val values = AtomicLongArray(capacity * WIDTH)
    @Volatile private var latest = 0L

    fun mark(kind: FreshnessMark, time: Long, a: Long = 0, b: Long = 0, c: Long = 0,
             d: Long = 0, e: Long = 0, f: Long = 0, g: Long = 0) {
        val next = latest + 1
        val offset = offset(next)
        values.set(offset, -next)
        values.set(offset + 1, kind.ordinal.toLong())
        values.set(offset + 2, time)
        values.set(offset + 3, a)
        values.set(offset + 4, b)
        values.set(offset + 5, c)
        values.set(offset + 6, d)
        values.set(offset + 7, e)
        values.set(offset + 8, f)
        values.set(offset + 9, g)
        values.set(offset, next)
        latest = next
    }

    fun capture(at: Long, limit: Int = capacity): List<LongArray> {
        val last = latest
        // Search newest-first so work and retained allocations are limited even if publication continued.
        val records = ArrayList<LongArray>(limit)
        for (sequence in last downTo (last - capacity + 1).coerceAtLeast(1)) {
            if (records.size == limit) break
            val offset = offset(sequence)
            if (values.get(offset) != sequence || values.get(offset + 2) > at) continue
            val row = LongArray(WIDTH - 1) { values.get(offset + 1 + it) }
            if (values.get(offset) == sequence && row[1] <= at) records.add(row)
        }
        records.reverse()
        return records
    }

    private fun offset(sequence: Long) = ((sequence - 1) % capacity).toInt() * WIDTH

    private companion object { const val WIDTH = 10 }
}

internal class FreshnessDecision(
    val reason: FreshnessReason, val basisUs: Long, val decisionUs: Long,
    val epoch: Long, val generation: Long, val command: Long, val grantedUs: Long, val snapshot: PhoneSnapshot
) {
    // Only the original session's sender updates this first submission attempt.
    @Volatile var socket: FreshnessSocket? = null
}

internal data class FreshnessSocket(val sequence: Long, val epoch: Long, val startUs: Long, val returnedUs: Long = 0)
internal data class FreshnessRead(val wakeUs: Long, val readBeforeUs: Long, val readUs: Long,
                                  val wakeLateUs: Long, val nextSequence: Long)

internal class InputFreshnessDiagnostics {
    val main = FreshnessLane(64)
    val touch = FreshnessLane(8)
    @Volatile var gyro: FreshnessLane? = null
    private val incidents = AtomicReferenceArray<Incident>(3)
    private val incidentCount = AtomicInteger()

    private class Incident(val session: Long, val decision: FreshnessDecision, val read: FreshnessRead?,
                           val main: List<LongArray>, val touch: List<LongArray>, val gyro: List<LongArray>,
                           val sender: List<LongArray>)

    fun preserve(session: Long, decision: FreshnessDecision, read: FreshnessRead?, sender: FreshnessLane) {
        val index = incidentCount.getAndIncrement()
        if (index >= incidents.length()) return
        val at = decision.decisionUs
        incidents.set(index, Incident(session, decision, read, main.capture(at, 24), touch.capture(at, 3),
            gyro?.capture(at, 4).orEmpty(), sender.capture(at, 4)))
    }

    fun report(): String = buildString {
        append("Input freshness incidents (elapsed realtime µs; named uptime fields are ms)")
        val retained = (0 until incidents.length()).mapNotNull(incidents::get).sortedBy { it.decision.decisionUs }
        if (retained.isEmpty()) append(": none")
        for (incident in retained) {
            val d = incident.decision
            val p = d.snapshot
            val r = incident.read
            val socket = d.socket
            append("\n").append(d.reason).append(" session=").append(incident.session)
            append(" epoch=").append(d.epoch).append(" armGen=").append(d.generation)
            append(" command=").append(d.command).append(" grantedUs=").append(d.grantedUs)
            append(" basisUs=").append(d.basisUs).append(" decisionUs=").append(d.decisionUs)
            append("\n  snapshot: id=${p.publicationId} producedUs=${p.producedUs} sensorUs=${p.sensorUs}")
            append(" sourceUs=${p.steeringUs} gen=${p.armGeneration} epoch=${p.recoveryEpoch}")
            append(" mode=${if (p.gyro) "GYRO" else "TOUCH"} disabled=${p.disabledReason}")
            if (p.producedUs > 0) append(" ageAtBasisUs=${d.basisUs - p.producedUs} ageAtDecisionUs=${d.decisionUs - p.producedUs}")
            if (r != null) {
                append("\n  sender: nextSeq=${r.nextSequence} wakeUs=${r.wakeUs} wakeLateUs=${r.wakeLateUs}")
                if (r.wakeLateUs >= 0) append(" estimatedDueUs=${r.wakeUs - r.wakeLateUs}")
                append(" readBeforeUs=${r.readBeforeUs} readEndUs=${r.readUs} readToDecisionUs=${d.decisionUs - r.readUs}")
                if (p.producedUs > 0)
                    append(" readAgeRangeUs=${r.readBeforeUs - p.producedUs}..${r.readUs - p.producedUs}")
            }
            append("\n  Suspend UDP: ")
            if (socket == null) append("no correlated socket attempt")
            else append("seq=${socket.sequence} epoch=${socket.epoch} startUs=${socket.startUs} returnedUs=${socket.returnedUs}")
            // Keep the complete correlation and latest history for the first incident within the report budget.
            renderLane("main", incident.main)
            renderLane("touch", incident.touch)
            renderLane("gyro", incident.gyro)
            renderLane("sender history", incident.sender)
        }
        if (retained.isNotEmpty()) {
            append("\n  Zero timestamps are unavailable; wakeLateUs=-1 is the first attempt.")
            append("\n  Publication sources: 0=fallback 1=touch 2=gyro 3=settings; modes: 0=touch 1=gyro")
            for (kind in FreshnessMark.entries) append("\n  ").append(kind).append(": ").append(kind.fields)
        }
        val omitted = incidentCount.get() - incidents.length()
        if (omitted > 0) append("\nAdditional incidents omitted: ").append(omitted)
    }

    private fun StringBuilder.renderLane(label: String, records: List<LongArray>) {
        if (records.isEmpty()) return
        append("\n  ").append(label).append(" (name @elapsed values)")
        for (row in records) {
            val kind = FreshnessMark.entries[row[0].toInt()]
            val count = kind.fields.count { it == ' ' } + 1
            append("\n    ").append(kind).append(" @").append(row[1]).append(" ")
            for (index in 2 until count + 2) {
                if (index > 2) append(' ')
                append(row[index])
            }
        }
    }
}
