package com.drivebench.controller

import java.io.Writer
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicIntegerArray

/** UI owns touch/publication state. UDP senders only append completed submissions. */
class AndroidLatencyTrace {
    companion object {
        const val CAPACITY = 81_920
        const val EVENT_CAPACITY = 163_840
    }

    enum class Event { feedback, gyro, feedbackWarning }

    data class Stamp(val run: Run, val publishedUs: Long, val touchPublicationUs: Long)

    @Volatile var active: Run? = null
        private set
    private var pendingTouchUs = 0L
    private var pendingTouches = 0
    private var touchPublicationUs = 0L

    internal fun start(transport: String = "", inputRateHz: Int = 60, minimal: Boolean = BuildConfig.MINIMAL_DIAGNOSTICS, atUs: Long = 0) {
        clearTouch()
        active = Run(minimal, transport, inputRateHz, atUs)
    }

    fun stop(atUs: Long = 0): Run? = active.also { active = null; it?.compact?.stop(atUs); clearTouch() }

    fun touch(atUs: Long) {
        val run = active ?: return
        if (run.compact != null) return
        pendingTouchUs = atUs
        pendingTouches++
    }

    fun clearTouch() {
        pendingTouchUs = 0
        pendingTouches = 0
        touchPublicationUs = 0
    }

    fun publish(run: Run, atUs: Long): Stamp {
        if (pendingTouches > 0) {
            run.publication(atUs, pendingTouchUs, pendingTouches)
            touchPublicationUs = atUs
            pendingTouchUs = 0
            pendingTouches = 0
        }
        return Stamp(run, atUs, touchPublicationUs)
    }

    class Run internal constructor(minimal: Boolean = false, transport: String = "", inputRateHz: Int = 60, startedUs: Long = 0) {
        internal val compact = if (minimal) CompactAndroidTrace(transport, inputRateHz, startedUs) else null
        internal val precision = if (BuildConfig.DB11 && minimal) PrecisionTrace() else null
        // A capture never overwrites earlier data. The UDP buffer can have writers from
        // an ending session and its replacement, so each slot has a commit marker.
        private val publications = LongArray(if (minimal) 0 else CAPACITY * 3)
        private var publicationCount = 0
        private val sends = LongArray(if (minimal) 0 else CAPACITY * 13)
        private val sendCount = AtomicInteger()
        private val committed = AtomicIntegerArray(if (minimal) 0 else CAPACITY)
        private val events = LongArray(if (minimal) 0 else EVENT_CAPACITY * 8)
        private val eventCount = AtomicInteger()
        private val eventCommitted = AtomicIntegerArray(if (minimal) 0 else EVENT_CAPACITY)
        // The cockpit updates warning visibility on the main looper.
        private var warningVisible = false
        private var compactWarning: HudState? = null
        val hasRoom get() = compact != null || sendCount.get() < CAPACITY

        fun publication(atUs: Long, touchUs: Long, touchCount: Int) {
            val i = publicationCount++
            if (i >= CAPACITY) return
            val row = i * 3
            publications[row] = atUs
            publications[row + 1] = touchUs
            publications[row + 2] = touchCount.toLong()
        }

        fun sent(session: Long, sequence: Long, stamp: Stamp?, wakeUs: Long, wakeGapUs: Long,
                 encodeUs: Long, encodedUs: Long, sendUs: Long, submittedUs: Long, producedUs: Long, sourceUs: Long, armed: Boolean) {
            val i = sendCount.getAndIncrement()
            if (i >= CAPACITY) return
            val row = i * 13
            sends[row] = session
            sends[row + 1] = sequence
            sends[row + 2] = stamp?.publishedUs ?: 0
            sends[row + 3] = if (armed) stamp?.touchPublicationUs ?: 0 else 0
            sends[row + 4] = wakeUs
            sends[row + 5] = wakeGapUs
            sends[row + 6] = encodeUs
            sends[row + 7] = encodedUs
            sends[row + 8] = sendUs
            sends[row + 9] = submittedUs
            sends[row + 10] = producedUs
            sends[row + 11] = sourceUs
            sends[row + 12] = if (armed) 1 else 0
            committed.set(i, 1)
        }

        fun event(kind: Event, session: Long, key: Long, atUs: Long, a: Long = 0,
                  b: Long = 0, c: Long = 0, flags: Int = 0) {
            if (compact != null) {
                if (kind == Event.feedback) compact.feedback(session, key, atUs, b, c, flags)
                return
            }
            val i = eventCount.getAndIncrement()
            if (i >= EVENT_CAPACITY) return
            val row = i * 8
            events[row] = kind.ordinal.toLong()
            events[row + 1] = session
            events[row + 2] = key
            events[row + 3] = atUs
            events[row + 4] = a
            events[row + 5] = b
            events[row + 6] = c
            events[row + 7] = flags.toLong()
            eventCommitted.set(i, 1)
        }

        fun warning(visible: Boolean, session: Long, atUs: Long) {
            if (visible == warningVisible) return
            warningVisible = visible
            event(Event.feedbackWarning, session, 0, atUs, flags = if (visible) 1 else 0)
        }

        internal fun connectionWarning(state: HudState?, session: Long, atUs: Long) {
            if (state == compactWarning) return
            compactWarning = state
            compact?.warning(session, atUs, state)
        }

        /** Export the stopped run on a worker. A send still in progress at export is omitted. */
        fun write(out: Writer) {
            compact?.let { it.write(out); precision?.write(out); return }
            out.appendLine("drivebench-latency-v1,android")
            out.appendLine("build,${BuildConfig.VERSION_NAME},${BuildConfig.SOURCE_REVISION}")
            for (i in 0 until minOf(publicationCount, CAPACITY)) {
                val row = i * 3
                out.appendLine("publication,${publications[row]},${publications[row + 1]},${publications[row + 2]}")
            }
            val claimed = sendCount.get()
            var incomplete = 0
            for (i in 0 until minOf(claimed, CAPACITY)) {
                if (committed.get(i) == 0) { incomplete++; continue }
                out.append("send")
                for (j in 0 until 13) out.append(',').append(sends[i * 13 + j].toString())
                out.append('\n')
            }
            out.appendLine("coverage,${publicationCount},$claimed,$incomplete,$CAPACITY")
            val claimedEvents = eventCount.get()
            var incompleteEvents = 0
            for (i in 0 until minOf(claimedEvents, EVENT_CAPACITY)) {
                if (eventCommitted.get(i) == 0) { incompleteEvents++; continue }
                val row = i * 8
                out.append(Event.entries[events[row].toInt()].name)
                for (j in 1 until 8) out.append(',').append(events[row + j].toString())
                out.append('\n')
            }
            out.appendLine("event-coverage,$claimedEvents,$incompleteEvents,$EVENT_CAPACITY")
        }
    }
}
