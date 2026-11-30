package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class LinkTimingAndWifiTest {
    private class TestLock : ScopedWifiLease.Lock {
        override var isHeld = false
            private set
        var acquisitions = 0
        var releases = 0
        var failAfterAcquiring = false
        var failRelease = false

        override fun acquire() {
            assertFalse(isHeld)
            acquisitions++
            isHeld = true
            if (failAfterAcquiring) throw SecurityException()
        }

        override fun release() {
            assertTrue(isHeld)
            releases++
            if (failRelease) throw IllegalStateException()
            isHeld = false
        }
    }

    private fun lease(enabled: Boolean = true, supported: Boolean = true, create: () -> ScopedWifiLease.Lock?) =
        ScopedWifiLease(enabled, supported, create, { 42L }, {})

    private fun connection(lease: ScopedWifiLease) =
        ConnectionAttempt(lease::beginPairing, lease::endConnection)

    @Test fun pairingRequestsWifiBeforeTransportAndRetainsItThroughDrivingStates() {
        val lock = TestLock()
        val lease = lease { lock }
        val connection = connection(lease)
        val state = SessionCoordinator(PauseHistory())
        connection.start { token ->
            assertTrue(connection.isCurrent(token))
            assertTrue("The pairing worker can send immediately", lock.isHeld)
            assertTrue(lease.report().contains("elapsedUs=42 acquired (pairing began) held=true"))
        }

        state.connected()
        state.ack(ControlAck(false, true, true, 1, 0, "Ready", true), 1_000_000)
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        assertTrue(lock.isHeld)
        assertTrue(state.sending(1, SendPlan(1, false, false), 1_000_000))
        state.feedback(1, 0, 1_000_000)
        assertTrue(state.activateAt(1_001_000))
        state.ack(ControlAck(true, true, true, 2, 1, "Driving", true), 1_002_000)
        assertTrue(lock.isHeld)
        state.ack(ControlAck(false, true, true, 3, 1, "Recovering", true, recovering = true), 1_003_000)
        assertEquals(DrivePhase.RECOVERING, state.view.phase)
        assertTrue(lock.isHeld)
        state.release(PauseCause.DISCONNECT_REQUESTED, 1_004_000)
        state.ack(ControlAck(false, true, true, 4, 2, "Stopped", true), 1_005_000)
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        assertTrue(lock.isHeld)
        assertEquals(1, lock.acquisitions)
        assertEquals(0, lock.releases)
        connection.end("disconnected")
        assertFalse(lock.isHeld)
        assertEquals(1, lock.releases)
    }

    @Test fun allTerminalConnectionPathsReleaseAndAllowSubsequentPairing() {
        val lock = TestLock()
        var creations = 0
        val lease = lease { creations++; lock }
        val connection = connection(lease)
        val reasons = listOf("pairing cancelled", "pairing timed out waiting for Wi-Fi", "pairing timed out",
            "pairing failed", "connection failed", "connection teardown", "disconnected")
        for ((index, reason) in reasons.withIndex()) {
            connection.start { token ->
                assertTrue(lock.isHeld)
                connection.end(reason, token)
                assertFalse(connection.isCurrent(token))
            }
            connection.end(reason)
            assertFalse(lock.isHeld)
            assertEquals(index + 1, lock.releases)
            assertTrue(lease.report().contains("released ($reason)"))
        }
        assertEquals(reasons.size, lock.acquisitions)
        assertEquals(1, creations)
    }

    @Test fun cancelledAttemptCannotReleaseReplacementAndFailedLaunchReleases() {
        val lock = TestLock()
        val lease = lease { lock }
        val connection = connection(lease)
        lateinit var cancelled: ConnectionAttempt.Token
        connection.start { cancelled = it }
        connection.end("pairing cancelled")
        connection.start { current ->
            connection.end("pairing timed out", cancelled)
            assertTrue(connection.isCurrent(current))
            assertTrue(lock.isHeld)
        }
        connection.end("disconnected")
        assertThrows(SecurityException::class.java) { connection.start { throw SecurityException() } }
        assertFalse(lock.isHeld)
        assertEquals(3, lock.acquisitions)
        assertEquals(3, lock.releases)
        assertTrue(lease.report().contains("released (pairing worker failed to start)"))
    }

    @Test fun activityAndScreenChangesFollowConnectionTeardown() {
        val lock = TestLock()
        val lease = lease { lock }
        val connection = connection(lease)
        val state = SessionCoordinator(PauseHistory())
        connection.start { state.connected() }

        // The UI can be recreated, backgrounded, or screen-off while the transport
        // is still open. Drive-state changes alone do not end that transport.
        state.release(PauseCause.APP_BACKGROUND, 1_000_000)
        assertTrue(state.view.connected)
        assertTrue(lock.isHeld)
        assertEquals(1, lock.acquisitions)
        assertEquals(0, lock.releases)

        // Task removal closes local resources without waiting for a Receiver acknowledgement.
        state.close(1_001_000)
        connection.end("task removed")
        lease.retryCleanup()
        assertFalse(lock.isHeld)
        assertFalse(state.view.connected)
        assertFalse(connection.isActive)
        assertEquals(1, lock.releases)
        repeat(4) {
            connection.start { assertTrue(lock.isHeld) }
            connection.end("task removed during pairing")
            assertFalse(lock.isHeld)
            assertFalse(connection.isActive)
        }
        assertEquals(5, lock.acquisitions)
        assertEquals(5, lock.releases)
    }

    @Test fun unsupportedDisabledAndFailedWifiRequestsAllowPairingWorkerToStart() {
        val unsupported = lease(supported = false) { fail("must not create an unsupported lock"); null }
        val disabled = lease(enabled = false) { fail("must not create a disabled lock"); null }
        val absent = lease { null }
        val cases = listOf(
            unsupported to "unavailable before Android 10",
            disabled to "disabled by build configuration",
            absent to "WifiManager unavailable"
        )
        for ((lease, message) in cases) {
            val connection = connection(lease)
            connection.start { assertTrue(connection.isCurrent(it)) }
            connection.end("disconnected")
            assertTrue(lease.report().contains(message))
        }

        val lock = TestLock().apply { failAfterAcquiring = true }
        val lease = lease { lock }
        val connection = connection(lease)
        connection.start {
            assertTrue(connection.isCurrent(it))
            assertFalse(lock.isHeld)
        }
        assertEquals(1, lock.acquisitions)
        assertEquals(1, lock.releases)
        assertTrue(lease.report().contains("acquisition failed (SecurityException)"))
        connection.end("disconnected")
        lock.failAfterAcquiring = false
        connection.start { assertTrue(lock.isHeld) }
        connection.end("disconnected")
        assertFalse(lock.isHeld)
    }

    @Test fun releaseFailureKeepsTheExistingRequestForCleanup() {
        val lock = TestLock()
        val lease = lease { lock }
        val connection = connection(lease)
        connection.start { assertTrue(lock.isHeld) }
        lock.failRelease = true
        repeat(2) { connection.end("disconnected") }
        assertEquals(1, lock.releases)
        assertTrue(lease.report().contains("release failed (disconnected, IllegalStateException) held=true"))
        connection.start { assertTrue(lock.isHeld) }
        assertEquals(1, lock.acquisitions)
        lock.failRelease = false
        lease.close()
        assertFalse(lock.isHeld)
        assertEquals(2, lock.releases)
    }

    @Test fun timingUsesEchoPhoneClockAndPcResidenceSeparatelyAndIsBounded() {
        val timing=LinkTiming()
        val snapshot=PhoneSnapshot(producedUs=999_000,armGeneration=4,disabledReason=DisabledReason.ENGINE_PAUSED)
        timing.wake(1_000_000,snapshot);timing.wake(1_025_000,snapshot)
        timing.sent(1_025_000,1_027_000)
        timing.feedback(1_030_000,1_020_000,900_000_000,900_003_000)
        repeat(20) { timing.pause(1_030_000L+it,"event $it",DrivePhase.DRIVING,4,2) }
        val report=timing.report()
        assertTrue(report.contains("wake 25ms"));assertTrue(report.contains("send 2ms"))
        assertTrue(report.contains("echo elapsed 10ms"));assertTrue(report.contains("PC residence 3ms"))
        assertEquals(6,report.lineSequence().count { it.startsWith("- ") });assertTrue(report.length<5000)
        assertFalse(report.contains("event 0;"));assertTrue(report.contains("ENGINE_PAUSED"))
    }
}
