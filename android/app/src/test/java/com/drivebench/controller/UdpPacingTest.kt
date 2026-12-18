package com.drivebench.controller

import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import org.junit.Assert.*
import org.junit.Test

class UdpPacingTest {
    @Test fun baselineAndStoredRates() {
        assertEquals(listOf(60, 120, 240, 500), UdpRate.entries.map { it.hz })
        for (retired in listOf(90, 144, 165, 200)) assertEquals(UdpRate.EXPERIMENT_120, UdpRate.fromHz(retired))
        assertEquals(UdpRate.EXPERIMENT_120, UdpRate.fromHz(0))
        for (rate in UdpRate.entries) assertEquals(rate, UdpRate.fromHz(rate.hz))
        assertEquals(16_667_000L, UdpRate.BASELINE.delayAfterSend(0))
        assertEquals(16_667_000L, UdpRate.BASELINE.delayAfterSend(40_000_000))
    }

    @Test fun experimentalCompensationIsBounded() {
        for (rate in UdpRate.entries.drop(1)) {
            val period = 1_000_000_000L / rate.hz
            assertEquals(period, rate.delayAfterSend(0))
            assertEquals(period - 125_000, rate.delayAfterSend(125_000))
            assertEquals(period - minOf(500_000L, period / 8), rate.delayAfterSend(500_000))
            assertEquals(period - period / 8, rate.delayAfterSend(40_000_000))
        }
    }

    @Test fun changingRateAndStalledAttemptNeverReplayASend() {
        val rates = UdpRate.entries + UdpRate.BASELINE
        var rate = UdpRate.BASELINE
        val wakes = mutableListOf<Long>()
        val completed = mutableListOf<Long>()
        runPacedUdpSender({ rate }) { _, _ ->
            wakes += System.nanoTime()
            if (completed.size == rates.size) return@runPacedUdpSender false
            rate = rates[completed.size]
            if (rate == UdpRate.EXPERIMENT_120) Thread.sleep(35)
            completed += System.nanoTime()
            true
        }
        assertEquals(rates.size + 1, wakes.size)
        rates.forEachIndexed { index, selected ->
            assertTrue(wakes[index + 1] - completed[index] >= selected.delayAfterSend(Long.MAX_VALUE))
        }
    }

    @Test fun interruptStopsWorker() {
        val first = CountDownLatch(1)
        val thread = Thread {
            runPacedUdpSender({ UdpRate.BASELINE }) { _, _ ->
                first.countDown()
                true
            }
        }.apply { isDaemon = true; start() }
        try {
            assertTrue(first.await(1, TimeUnit.SECONDS))
        } finally {
            thread.interrupt()
            thread.join(1_000)
        }
        assertFalse(thread.isAlive)
    }
}
