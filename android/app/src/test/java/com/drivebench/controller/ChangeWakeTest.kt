package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class ChangeWakeTest {
    private val rate = UdpRate.EXPERIMENT_500

    @Test fun onlyWireChangesAndWithdrawalWakeMovement() {
        val a = PhoneSnapshot(enabled = true)
        assertFalse(LanWire.changed(a, a.copy(producedUs = 5, controls = Controls(.000001f))))
        for (c in listOf(Controls(-.1f), Controls(brake = .1f), Controls(throttle = .1f)))
            assertTrue(LanWire.changed(a, a.copy(controls = c)))
        assertTrue(LanWire.changed(a, PhoneSnapshot()))
        assertFalse(LanWire.changed(PhoneSnapshot(), PhoneSnapshot(Controls(.1f))))
    }

    @Test fun oneAdvancePerSlotEvenUnderSaturation() {
        val w = ChangeWake()
        var started = 0L
        for (slot in 1..2000) {
            w.schedule(rate, started + 80000, started + 2000000)
            val due = w.deadline(1)
            assertTrue(due >= started + 1080000)
            assertTrue(due >= slot * 2000000L - 800000)
            assertEquals(slot * 2000000L, w.deadline(0))
            started = due
        }
    }

    @Test fun stallAndRateChangeDiscardDebt() {
        val w = ChangeWake()
        w.schedule(rate, 50000, 2000000)
        assertFalse(w.eligible(1199999))
        assertTrue(w.eligible(1200000))
        assertEquals(1200000L, w.deadline(1))
        assertEquals(1500000L, w.deadline(1500000))
        assertEquals(2000000L, w.deadline(3000000))
        w.schedule(rate, 31000000, 32750000)
        assertEquals(32000000L, w.deadline(1))
        w.schedule(UdpRate.BASELINE, 0, 0)
        w.schedule(rate, 1, 2000000)
        assertEquals(2000000L, w.deadline(0))
    }

    @Test fun coalescedSignalsDuringSendAndHeartbeat() {
        val w = ChangeWake()
        var start = 0L
        var n = 0
        runPacedUdpSender({ rate }, w) { now, due ->
            assertTrue(now >= due)
            when (n++) {
                0 -> { start = now; repeat(128) { w.signal() } }
                1 -> assertTrue(due >= start + 1000000)
                2 -> assertTrue(due >= start + 4000000)
            }
            n < 3
        }
        assertEquals(3, n)
    }
}
