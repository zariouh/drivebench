package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class CockpitReadoutScheduleTest {
    @Test fun theReadoutUsesOneScheduledRefresh() {
        var wake: Runnable? = null
        var refreshes = 0
        val schedule = CockpitReadoutSchedule({ 1_000_000 }, { task, delay ->
            assertEquals(100L, delay)
            assertNull(wake)
            wake = task
        }, { wake = null }) { refreshes++ }
        repeat(10) { schedule.schedule() }
        val pending = checkNotNull(wake)
        wake = null
        pending.run()
        assertEquals(1, refreshes)
        schedule.schedule()
        schedule.stop()
        assertNull(wake)
    }
}
