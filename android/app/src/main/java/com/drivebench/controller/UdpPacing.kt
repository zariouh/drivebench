package com.drivebench.controller

import java.util.concurrent.locks.LockSupport

internal enum class UdpRate(val hz: Int, private val periodNs: Long) {
    BASELINE(60, 16_667_000),
    EXPERIMENT_120(120, 8_333_333),
    EXPERIMENT_240(240, 4_166_666),
    EXPERIMENT_500(500, 2_000_000);

    // Stay within Android’s ordinary 200 Hz sensor limit, even on a faster touch link.
    val gyroTargetUs get() = maxOf(5_000, (periodNs + 500).toInt() / 1_000)
    fun gyroRequestUs(sensorMinimumUs: Int): Int = maxOf(gyroTargetUs, sensorMinimumUs)
    fun hintFor(peerMax: Int): Int = if (hz >= 240 && hz <= peerMax) hz else 0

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

// Session-local hint only. The sender always samples the ordinary latest state and
// passes the same freshness, ownership and authentication gates as a periodic send.
internal class ChangeWake {
    private val first = java.util.concurrent.atomic.AtomicLong()
    @Volatile private var waiter: Thread? = null
    private var nominal = 0L
    @Volatile private var earliest = Long.MAX_VALUE

    // A movement before the window is already in the mailbox. Do not spend
    // the advance on this older value. The heartbeat still picks it up.
    // Digital edges and withdrawal instead request the earliest legal send.
    fun signal(movement: Boolean = false) {
        val at = System.nanoTime()
        if (movement && !eligible(at)) return
        if (first.compareAndSet(0, at)) waiter?.let { LockSupport.unpark(it) }
    }

    fun eligible(at: Long) = at >= earliest

    fun consume() {
        earliest = Long.MAX_VALUE
        first.set(0)
    }

    // Borrow at most 0.8 ms per slot, never a second slot. A stall moves the entire
    // schedule forward. Even a pending change must wait 1 ms after completion.
    fun schedule(rate: UdpRate, completed: Long, periodic: Long) {
        if (rate != UdpRate.EXPERIMENT_500) {
            nominal = 0
            return
        }
        nominal = if (nominal == 0L) periodic else maxOf(periodic, nominal + 2_000_000)
        earliest = maxOf(completed + 1_000_000, nominal - 800_000)
    }

    fun deadline(signal: Long): Long =
        if (signal == 0L) nominal else signal.coerceIn(earliest, nominal)

    fun await(thread: Thread, rate: () -> UdpRate): Long {
        waiter = thread
        try {
            while (!thread.isInterrupted) {
                val due = deadline(if (rate() == UdpRate.EXPERIMENT_500) first.get() else 0L)
                val remaining = due - System.nanoTime()
                if (remaining <= 0) return due
                LockSupport.parkNanos(remaining)
            }
            return nominal
        } finally {
            waiter = null
        }
    }
}

internal fun runPacedUdpSender(rate: () -> UdpRate, wake: ChangeWake? = null, sendNext: PacedSend) {
    val thread = Thread.currentThread()
    var priorDeadline = 0L
    while (!thread.isInterrupted) {
        wake?.consume() // Before snapshot selection so publications during encoding survive.
        val started = System.nanoTime()
        if (!sendNext.send(started, priorDeadline)) return
        val completed = System.nanoTime()
        val selected = rate()
        val due = completed + selected.delayAfterSend(completed - started)
        wake?.schedule(selected, completed, due)
        if (wake != null && selected == UdpRate.EXPERIMENT_500) {
            priorDeadline = wake.await(thread, rate)
            continue
        }
        priorDeadline = due
        while (!thread.isInterrupted) {
            val remaining = due - System.nanoTime()
            if (remaining <= 0) break
            LockSupport.parkNanos(remaining)
        }
    }
}
