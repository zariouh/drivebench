package com.drivebench.controller

import java.util.concurrent.locks.LockSupport

internal enum class UdpRate(val hz: Int, private val periodNs: Long) {
    BASELINE(60, 16_667_000),
    EXPERIMENT_90(90, 11_111_111),
    EXPERIMENT_120(120, 8_333_333),
    EXPERIMENT_144(144, 6_944_444),
    EXPERIMENT_165(165, 6_060_606),
    EXPERIMENT_200(200, 5_000_000),
    EXPERIMENT_240(240, 4_166_666),
    EXPERIMENT_500(500, 2_000_000);

    // Stay within Android’s ordinary 200 Hz sensor limit, even on a faster touch link.
    val gyroTargetUs get() = maxOf(5_000, (periodNs + 500).toInt() / 1_000)
    fun gyroRequestUs(sensorMinimumUs: Int): Int = maxOf(gyroTargetUs, sensorMinimumUs)
    fun hintFor(peerMax: Int): Int = if (hz >= 165 && hz <= peerMax) hz else 0

    fun delayAfterSend(workNs: Long): Long {
        if (this == BASELINE) return periodNs
        // Correct for ordinary processing time, but never repay a missed slot.
        return periodNs - workNs.coerceIn(0, periodNs / 8)
    }

    companion object {
        val DEFAULT = EXPERIMENT_120
        fun fromHz(hz: Int) = entries.firstOrNull { it.hz == hz } ?: DEFAULT
    }
}

internal fun interface PacedSend { fun send(startedNs: Long, dueNs: Long): Boolean }

/** One wait per attempt. A late wake still performs just one latest-state send. */
internal fun runPacedUdpSender(rate: () -> UdpRate, sendNext: PacedSend) {
    val thread = Thread.currentThread()
    var priorDeadline = 0L
    while (!thread.isInterrupted) {
        val started = System.nanoTime()
        if (!sendNext.send(started, priorDeadline)) return
        val completed = System.nanoTime()
        val due = completed + rate().delayAfterSend(completed - started)
        priorDeadline = due
        while (!thread.isInterrupted) {
            val remaining = due - System.nanoTime()
            if (remaining <= 0) break
            LockSupport.parkNanos(remaining)
        }
    }
}
