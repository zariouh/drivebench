package com.drivebench.controller

import java.nio.ByteBuffer
import java.nio.ByteOrder
import org.junit.Assert.*
import org.junit.Test

class GameButtonTapTest {
    @Test fun oneTapIsRetainedAtNormalCadenceAndNeverRetimestamped() {
        val tap = GameButtonTap()
        assertTrue(tap.tap(1_000_000, 3))
        assertEquals(1_000_000L, tap.current(1_016_667, 3))
        assertEquals(1_000_000L, tap.current(1_033_334, 3))
        assertEquals(0L, tap.current(1_040_000, 3))
        assertEquals(0L, tap.current(1_020_000, 4))
        assertFalse(tap.tap(1_100_000, 3))
        assertTrue(tap.tap(1_130_000, 3))
        tap.cancel()
        assertEquals(0L, tap.current(1_131_000, 3))
    }

    @Test fun idleTapDoesNotArmAndOnlyNegotiatedPacketsCarryIt() {
        val state = SessionCoordinator(PauseHistory())
        state.connected(1_000_000)
        state.ack(ControlAck(false, true, true, 1, 0, "Connected", true), 1_000_001)
        assertTrue(state.tapGameButton(1_001_000))
        val snapshot = PhoneSnapshot(producedUs = 1_001_500, steeringUs = 1_001_500,
            disabledReason = DisabledReason.ENGINE_PAUSED)
        val plan = checkNotNull(state.plan(snapshot, 1_002_000, 0))
        assertEquals(1_001_000L, plan.gameTapUs)
        assertTrue(plan.buttonInteractive)
        assertFalse(plan.armed)
        assertEquals(LinkCommand(), state.command())
        val key = ByteArray(32)
        fun packet(v2: Boolean) = LanWire.input(1, 1, 1, key, snapshot, 1_002_000, false, false,
            buttonProtocol = v2, interactive = plan.buttonInteractive, gameTapUs = plan.gameTapUs)
        assertEquals(LanWire.INPUT_SIZE, packet(false).size)
        val encoded = packet(true)
        assertEquals(LanWire.BUTTON_INPUT_SIZE, encoded.size)
        assertTrue(LanWire.authentic(encoded, 80, key))
        assertEquals(1_001_000L, ByteBuffer.wrap(encoded).order(ByteOrder.LITTLE_ENDIAN).getLong(72))

        state.setInteractive(false, 1_003_000)
        assertFalse(state.tapGameButton(1_004_000))
        assertFalse(state.sending(1, plan, 1_004_000))
        val background = checkNotNull(state.plan(snapshot, 1_005_000, 0))
        assertFalse(background.buttonInteractive)
        assertEquals(0L, background.gameTapUs)
        state.setInteractive(true, 1_006_000)
        state.release(PauseCause.MODE_CHANGED, 1_007_000)
        assertEquals(0L, checkNotNull(state.plan(snapshot, 1_008_000, 0)).gameTapUs)
    }
}
