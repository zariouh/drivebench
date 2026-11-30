package com.drivebench.controller

/** Retransmit a deliberate click briefly at the normal input cadence with its original timestamp. */
internal class GameButtonTap {
    private var lastClick = 0L
    private var pending = 0L
    private var epoch = 0L

    fun tap(now: Long, epoch: Long): Boolean {
        if (now <= 0 || (lastClick != 0L && now - lastClick < 120_000)) return false
        lastClick = now
        pending = now
        this.epoch = epoch
        return true
    }

    fun current(now: Long, epoch: Long): Long =
        pending.takeIf { it != 0L && this.epoch == epoch && now - it in 0 until 40_000 } ?: 0

    fun cancel() { pending = 0L }
}
