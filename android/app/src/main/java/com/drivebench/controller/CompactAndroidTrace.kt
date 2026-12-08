package com.drivebench.controller

import java.io.Writer

/** Only counters and exceptional rows. Export seals each producer lane before formatting it. */
internal class CompactAndroidTrace(private val transport: String, private val inputRateHz: Int, startedUs: Long = 0) {
    companion object {
        private const val CAPACITY = 128
        private val bounds = longArrayOf(100, 250, 500, 1000, 2000, 5000, 10_000, 15_000,
            20_000, 25_000, 30_000, 40_000, 50_000, 75_000, 100_000, 150_000, 200_000)
    }

    internal class Metric(val name: String) {
        private var maximum = 0L
        private var missing = 0L
        private var count = 0L
        private var sum = 0L
        private val counts = LongArray(bounds.size + 1)

        fun add(us: Long) {
            if (us < 0) { missing++; return }
            count++
            sum += us
            var bin = 0
            while (bin < bounds.size && us >= bounds[bin]) bin++
            counts[bin]++
            if (us > maximum) maximum = us
        }

        fun writeInput(out: Writer, population: String) =
            out.appendLine("input_metric,$population,$name,$count,$missing,$maximum,$sum,${counts.joinToString(",")}")

        fun write(out: Writer) = out.appendLine("metric,$name,$maximum,${counts.joinToString(",")}")
    }

    private class Lane(val name: String) {
        private val events = LongArray(CAPACITY * 8)
        private var written = 0L
        var total = 0L
        var armed = 0L
        var failures = 0L
        var session = 0L
        var previous = 0L
        var firstArmed = 0L
        var lastArmed = 0L
        var firstSequence = 0L
        var lastSequence = 0L
        var previousArmed = false

        fun observe(session: Long, sequence: Long, at: Long, isArmed: Boolean = false): Long {
            if (this.session != session) {
                this.session = session
                previous = 0
                previousArmed = false
            }
            val gap = if (previous == 0L || (name == "sender" && (!isArmed || !previousArmed))) 0L else at - previous
            if (total++ == 0L) firstSequence = sequence
            lastSequence = sequence
            previous = at
            previousArmed = isArmed
            if (isArmed) {
                if (armed++ == 0L) firstArmed = at
                lastArmed = at
            }
            return gap
        }

        fun evidence(kind: Int, session: Long, sequence: Long, at: Long, a: Long = 0, b: Long = 0,
                     c: Long = 0, d: Long = 0) {
            val row = (written++ % CAPACITY).toInt() * 8
            events[row] = kind.toLong()
            events[row + 1] = session
            events[row + 2] = sequence
            events[row + 3] = at
            events[row + 4] = a
            events[row + 5] = b
            events[row + 6] = c
            events[row + 7] = d
        }

        fun write(out: Writer) {
            out.appendLine("coverage,$name,$total,$armed,$failures,$written,${(written - CAPACITY).coerceAtLeast(0)},$session,$firstSequence,$lastSequence,$firstArmed,$lastArmed")
            for (id in (written - CAPACITY).coerceAtLeast(0) until written) {
                out.append("outlier,$name")
                val row = (id % CAPACITY).toInt() * 8
                for (i in 0..7) out.append(',').append(events[row + i].toString())
                out.append('\n')
            }
        }
    }

    val input = CompactInputDiagnostics(startedUs)
    private val sender = Lane("sender")
    private val feedback = Lane("feedback")
    private val warnings = Lane("warning")
    private val submissionGap = Metric("sender-armed-gap")
    private val wakeLateness = Metric("sender-wake-lateness")
    private val callDuration = Metric("sender-send-call")
    private val feedbackGap = Metric("feedback-gap")
    private val feedbackProcessing = Metric("feedback-receipt-to-processed")
    @Volatile private var stopped = false

    // One producer per lane. A stopped run can have at most one in-flight update per lane.
    // The export locks each lane separately after stop, without locking any session state.
    fun sent(session: Long, sequence: Long, at: Long, late: Long, duration: Long, armed: Boolean) {
        synchronized(sender) {
            if (stopped) return
            val gap = sender.observe(session, sequence, at, armed)
            if (gap > 0) submissionGap.add(gap)
            wakeLateness.add(late)
            callDuration.add(duration)
            if (gap >= 50_000 || late >= 10_000 || duration >= 5_000)
                sender.evidence(1, session, sequence, at, gap, late, duration, if (armed) 1 else 0)
        }
    }

    fun failed(session: Long, sequence: Long, at: Long) = synchronized(sender) {
        if (!stopped) {
            sender.failures++
            sender.evidence(2, session, sequence, at)
        }
    }

    fun feedback(session: Long, sequence: Long, at: Long, processed: Long, echoed: Long, flags: Int) {
        synchronized(feedback) {
            if (stopped) return
            val gap = feedback.observe(session, sequence, at)
            if (gap > 0) feedbackGap.add(gap)
            feedbackProcessing.add(processed - at)
            if (gap >= 100_000 || processed - at >= 10_000)
                feedback.evidence(1, session, sequence, at, gap, processed - at, echoed, flags.toLong())
        }
    }

    fun warning(session: Long, at: Long, state: HudState?) = synchronized(warnings) {
        if (!stopped) {
            warnings.total++
            warnings.evidence(1, session, 0, at, if (state == null) 0 else 1, state?.ordinal?.toLong() ?: 0)
        }
    }

    fun stop(atUs: Long) { stopped = true; input.stop(atUs) }

    fun write(out: Writer) {
        check(stopped) { "Stop the timing run before exporting" }
        out.appendLine("drivebench-latency-minimal-v1,android")
        out.appendLine("build,${BuildConfig.VERSION_NAME},${BuildConfig.SOURCE_REVISION},minimal")
        out.appendLine("transport,${transport.replace('\n', ' ').replace('\r', ' ')}")
        out.appendLine("input_rate_hz,$inputRateHz")
        out.appendLine("histogram_upper_bounds_exclusive_us,${bounds.joinToString(",")},inf")
        // Drain updates that began before stop. Producers cannot modify a sealed lane.
        synchronized(sender) { }
        synchronized(feedback) { }
        synchronized(warnings) { }
        sender.write(out)
        submissionGap.write(out)
        wakeLateness.write(out)
        callDuration.write(out)
        feedback.write(out)
        feedbackGap.write(out)
        feedbackProcessing.write(out)
        warnings.write(out)
        input.write(out)
    }
}
