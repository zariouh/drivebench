package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

internal fun drivingDigital(at: Long, enabled: Boolean = true,
                            clock: java.util.function.LongSupplier? = null): SessionCoordinator {
    val state = SessionCoordinator(PauseHistory(), digitalClock = clock)
    state.connected()
    state.ack(ControlAck(false, true, true, 1, 0, "Ready", true), at - 10_000)
    state.sending(1, SendPlan(1, false, false), at - 10_000)
    state.feedback(1, 0, at - 10_000)
    assertTrue(state.activateAt(at - 9_000))
    state.ack(ControlAck(true, true, true, 2, 1, "Driving", true), at - 8_000)
    state.useDigital(enabled, at - 7_000)
    state.publishDigital(state.drivingSample(at))
    return state
}

internal fun SessionCoordinator.drivingSample(at: Long) = PhoneSnapshot(
    controls = Controls(throttle = .6f), producedUs = at, steeringUs = at, enabled = true,
    armGeneration = view.armGeneration, recoveryEpoch = view.epoch)

class DigitalInputTest {
    private val t = 1_010_000L
    private val state = drivingDigital(t)
    private fun down(key: XboxKey, at: Long = t + 1, gesture: DigitalGesture = DigitalGesture.HOLD) =
        state.digitalDown(key, gesture, at, at)
    private fun plan(at: Long) = checkNotNull(state.plan(state.drivingSample(at), at, at))
    private fun encode(plan: SendPlan, at: Long): ByteArray {
        val key = ByteArray(32)
        val packet = LanWire.InputEncoder(LanWire.PacketMac(key), true, plan.digitalStorage)
        packet.encode(1, 2, 2, state.drivingSample(at), at, plan.armed, false, false, plan.buttonInteractive, 0, false)
        assertTrue(LanWire.authentic(packet.bytes, 164, key))
        return packet.bytes
    }

    @Test fun concurrentTapsRepeatOriginalTimeAndNeverPulseCancellation() {
        for (key in listOf(XboxKey.A, XboxKey.B, XboxKey.X)) {
            val id = down(key, gesture = DigitalGesture.TAP)
            state.digitalFinish(key, id, t + 5, t + 6, key != XboxKey.X)
        }
        assertTrue(state.tapGameButton(t + 7))
        for (at in listOf(t + 10, t + 33_333, t + 40_010)) {
            val p = plan(at)
            val packet = encode(p, at)
            for (key in listOf(XboxKey.A, XboxKey.B, XboxKey.X, XboxKey.MENU)) {
                val offset = 80 + key.ordinal * 2
                val age = (packet[offset].toInt() and 255) or ((packet[offset+1].toInt() and 255) shl 8)
                val stamp = if (key == XboxKey.MENU) t + 7 else t + 5
                assertEquals(if (key == XboxKey.X || at - stamp >= 40_000) 65535 else (at - stamp).toInt(), age)
            }
        }
    }

    @Test fun preparedCancellationPreservesOtherButtonsAndDoesNotConsumeReplacement() {
        val id = down(XboxKey.LB)
        down(XboxKey.RB)
        val p = plan(t + 5)
        val before = encode(p, t + 5)
        state.digitalFinish(XboxKey.LB, id, t + 6, t + 6, false)
        val replacement = down(XboxKey.LB, t + 7)
        assertNotEquals(id, replacement)
        assertFalse(state.sending(2, p, t + 5, t + 8))
        assertTrue(p.reencode && p.extended && p.armed)
        assertEquals(512, p.digitalStorage.held)
        assertEquals(2, p.digitalStorage.contacts[8])
        assertArrayEquals(before.copyOf(72), encode(p, t + 5).copyOf(72))
        assertTrue(state.sending(2, p, t + 5, t + 9))
        state.digitalFinish(XboxKey.LB, id, t + 10, t + 10, true)
        val next = plan(t + 11)
        assertEquals(768, next.digitalStorage.held)
        assertEquals(3, next.digitalStorage.contacts[8])
    }

    @Test fun betweenPacketHoldBecomesOneTapButSubmittedHoldOnlyReleases() {
        val id = down(XboxKey.LB)
        val rb = down(XboxKey.RB)
        state.digitalFinish(XboxKey.LB, id, t + 3, t + 3, true)
        val p = plan(t + 10)
        assertEquals(t + 1, p.digitalStorage.tapsUs[8])
        assertTrue(state.sending(2, p, t + 10))
        state.digitalFinish(XboxKey.RB, rb, t + 12, t + 12, true)
        val next = plan(t + 13)
        assertEquals(0, next.digitalStorage.held)
        assertEquals(0L, next.digitalStorage.tapsUs[9])
    }

    @Test fun expiredOwnerCannotBeRenewedBySenderOrLateUp() {
        val ticket = down(XboxKey.Y)
        val p = plan(t + 49_999)
        assertEquals(t, p.digitalStorage.publishedUs)
        assertFalse(state.sending(2, p, t + 49_999, t + 50_000))
        assertTrue(p.reencode && !p.extended)
        assertTrue(state.sending(2, p, t + 49_999, t + 50_000))
        state.publishDigital(state.drivingSample(t + 51_000))
        state.digitalFinish(XboxKey.Y, ticket, t + 52_000, t + 52_000, true)
        val next = plan(t + 53_000)
        assertTrue(next.extended)
        assertEquals(0, next.digitalStorage.held)
        assertEquals(0L, next.digitalStorage.tapsUs[13])
        assertNotEquals(0L, down(XboxKey.Y, t + 54_000))
        state.publishDigital(state.drivingSample(t + 101_000))
        assertEquals(0, plan(t + 101_001).digitalStorage.held)
    }

    @Test fun firstDirectionWinsIncludingDuringTapRetransmission() {
        for ((key, opposite) in listOf(XboxKey.LEFT to XboxKey.RIGHT, XboxKey.UP to XboxKey.DOWN)) {
            val ticket = down(key, gesture = DigitalGesture.TAP)
            assertEquals(0L, down(opposite))
            state.digitalFinish(key, ticket, t + 2, t + 2, true)
            assertEquals(0L, down(opposite, t + 3))
        }
        encode(plan(t + 4), t + 4)
    }

    @Test fun optOutAndFocusBoundariesRetirePlansWithoutChangingMenuEligibility() {
        val legacy = drivingDigital(t, false)
        assertEquals(0L, legacy.digitalDown(XboxKey.A, DigitalGesture.TAP, t, t))
        assertTrue(legacy.tapGameButton(t))
        assertFalse(legacy.plan(legacy.drivingSample(t), t, t)!!.extended)
        down(XboxKey.LB)
        val p = plan(t + 4)
        state.useDigital(false, t + 5)
        assertFalse(state.sending(2, p, t + 4, t + 6))
        assertTrue(p.reencode && !p.extended)
        state.useDigital(true, t + 7)
        state.publishDigital(state.drivingSample(t + 8))
        val next = plan(t + 9)
        assertTrue(next.extended)
        assertNotEquals(p.digitalStorage.generation, next.digitalStorage.generation)
        assertEquals(0, next.digitalStorage.held)
        state.setInteractive(false, t + 10)
        assertFalse(state.sending(3, next, t + 9, t + 11))
        assertEquals(0L, down(XboxKey.A, t + 12))
        state.close(t + 13)
        assertEquals(0L, down(XboxKey.A, t + 14))
    }

    @Test fun withdrawOneCompletedTapAndRejectStaleReleaseAcrossBoundaries() {
        for (key in listOf(XboxKey.A, XboxKey.B)) {
            val ticket = down(key, gesture = DigitalGesture.TAP)
            state.digitalFinish(key, ticket, t + 2, t + 2, true)
        }
        val p = plan(t + 3)
        state.cancelDigital(t + 4, XboxKey.B)
        assertFalse(state.sending(2, p, t + 3, t + 5))
        assertTrue(p.reencode && p.extended)
        assertEquals(0L, p.digitalStorage.tapsUs[11])
        assertEquals(2, p.digitalStorage.contacts[11])
        assertEquals(t + 2, p.digitalStorage.tapsUs[10])
        assertTrue(state.sending(2, p, t + 3, t + 6))
        val old = down(XboxKey.LB, t + 7)
        state.cancelDigital(t + 8)
        state.publishDigital(state.drivingSample(t + 9))
        state.digitalFinish(XboxKey.LB, old, t + 10, t + 10, true)
        assertTrue(plan(t + 11).digitalStorage.tapsUs.all { it == 0L })
    }

    @Test fun newInteractionAfterAnOwnerGapSurvivesItsFirstPublication() {
        down(XboxKey.LB)
        state.publishDigital(state.drivingSample(t + 50_000))
        assertNotEquals(0L, down(XboxKey.A, t + 50_001))
        val p = plan(t + 50_002)
        assertTrue(p.extended)
        assertEquals(XboxKey.A.bit, p.digitalStorage.held)
        state.publishDigital(state.drivingSample(t + 50_003).copy(recoveryEpoch = 1))
        assertFalse(state.sending(2, p, t + 50_002, t + 50_004))
        assertTrue(p.reencode && !p.extended)
    }
}
