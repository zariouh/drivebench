package com.drivebench.controller

/** One UI wake-up. Bring the regular readout forward if displayed Resume will become unsafe. */
internal class CockpitReadoutSchedule(
    private val nowUs: () -> Long,
    private val post: (Runnable, Long) -> Unit,
    private val remove: (Runnable) -> Unit,
    private val refresh: () -> Unit
) {
    private var scheduledUs = Long.MAX_VALUE
    private val pulse = Runnable {
        scheduledUs = Long.MAX_VALUE
        refresh()
    }

    fun schedule(resumeCutoffUs: Long = Long.MAX_VALUE) {
        val now = nowUs()
        val next = minOf(now + 100_000, resumeCutoffUs)
        if (next >= scheduledUs) return
        stop()
        scheduledUs = next
        val remaining = (next - now).coerceAtLeast(0)
        post(pulse, (remaining + 999) / 1000)
    }

    fun stop() {
        if (scheduledUs == Long.MAX_VALUE) return
        remove(pulse)
        scheduledUs = Long.MAX_VALUE
    }
}
