package com.drivebench.controller

import android.os.Process
import android.os.SystemClock
import java.io.Writer

/** Opt-in engineering timing. Normal builds compile out the call sites. */
internal class ArtLabTrace {
    enum class Stage(val thresholdUs: Long) {
        TOUCH_EVENT_AGE(5_000), TOUCH_DISPATCH(5_000), INPUT_PUBLICATION(5_000),
        SENSOR_DELIVERY(5_000), SENSOR_CALLBACK(5_000), SENSOR_SAMPLE_GAP(30_000),
        GYRO_CALCULATION(5_000), GYRO_SAMPLE_TO_PUBLICATION(25_000),
        SENDER_WAKE_LATENESS(5_000), SENDER_PLAN(5_000), PACKET_ENCODING(5_000),
        INPUT_AUTHENTICATION(5_000), INPUT_MAC_SETUP(5_000),
        COMPONENT_SLOT_GAP(20_000),
        FIRST_SNAPSHOT_TO_SEND(25_000), SOCKET_SEND(5_000), FEEDBACK_AUTHENTICATION(5_000),
        FEEDBACK_STATE(5_000)
    }

    companion object {
        private const val capacity = 128
        private val bounds = longArrayOf(25, 50, 100, 250, 500, 1_000, 2_000, 5_000, 10_000,
            15_000, 20_000, 25_000, 30_000, 40_000, 50_000, 75_000, 100_000, 150_000)
        @Volatile internal var active: ArtLabTrace? = null
        fun nowUs(): Long = if (active == null) 0 else SystemClock.elapsedRealtimeNanos() / 1_000
    }

    private class Lane {
        val counts = LongArray(bounds.size + 1)
        val outliers = LongArray(capacity * 3)
        var atLeastThreshold = 0L
        var maximum = 0L
    }

    private val lanes = Array(Stage.entries.size) { Lane() }
    @Volatile private var stopped = false

    fun elapsed(stage: Stage, start: Long) {
        if (start == 0L) return
        val at = SystemClock.elapsedRealtimeNanos() / 1_000
        add(stage, at, at - start)
    }

    fun add(stage: Stage, end: Long, duration: Long) {
        if (duration < 0 || end <= 0) return
        val lane = lanes[stage.ordinal]
        synchronized(lane) {
            if (stopped) return
            var bin = 0
            while (bin < bounds.size && duration >= bounds[bin]) bin++
            lane.counts[bin]++
            lane.maximum = maxOf(lane.maximum, duration)
            if (duration >= stage.thresholdUs) {
                val row = (lane.atLeastThreshold++ % capacity).toInt() * 3
                lane.outliers[row] = end
                lane.outliers[row + 1] = duration
                lane.outliers[row + 2] = Process.myTid().toLong()
            }
        }
    }

    fun sampleCount(stage: Stage): Long {
        val lane = lanes[stage.ordinal]
        return synchronized(lane) { lane.counts.sum() }
    }

    fun write(out: Writer) {
        stopped = true
        out.appendLine("art-lab-v1,elapsed-realtime-us")
        out.appendLine("bounds_exclusive,${bounds.joinToString(",")},inf")
        for (stage in Stage.entries) {
            val lane = lanes[stage.ordinal]
            synchronized(lane) {
                val first = (lane.atLeastThreshold - capacity).coerceAtLeast(0)
                out.appendLine("metric,$stage,${lane.maximum},${stage.thresholdUs},${lane.atLeastThreshold},$first,${lane.counts.joinToString(",")}")
                for (i in first until lane.atLeastThreshold) {
                    val row = (i % capacity).toInt() * 3
                    out.appendLine("outlier,$stage,${lane.outliers[row]},${lane.outliers[row + 1]},${lane.outliers[row + 2]}")
                }
            }
        }
    }
}
