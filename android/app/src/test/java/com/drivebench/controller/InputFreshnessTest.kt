package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class InputFreshnessTest {
    private fun driving(): SessionCoordinator {
        val state = SessionCoordinator(PauseHistory())
        state.connected()
        state.ack(ControlAck(false,true,true,1,0,"Ready",true), 1_000_000)
        state.sending(1, SendPlan(1,false,false), 1_000_001)
        state.feedback(1, 0, 1_000_002)
        assertTrue(state.activateAt(1_001_000))
        state.ack(ControlAck(true,true,true,2,1,"Driving",true), 1_002_000)
        return state
    }

    private fun snapshot(at: Long, generation: Long = 1, gyro: Boolean = false, sensor: Long = at) =
        PhoneSnapshot(producedUs = at, steeringUs = at, sensorUs = sensor, gyro = gyro,
            enabled = true, armGeneration = generation, recoveryEpoch = 2)

    @Test fun normal60HzAndInclusive50MsBoundaryRemainArmed() {
        val state = driving()
        for (i in 0..3600) {
            val at = 1_003_000L + i * 16_667L
            val plan = state.plan(snapshot(at - 1_000, gyro = i % 2 == 0), at, at)!!
            assertTrue(plan.armed)
        }
        val at = 63_000_000L
        assertTrue(state.plan(snapshot(at - 50_000), at, at)!!.armed)
    }

    @Test fun genuineStaleSnapshotSuspendsAndRecoversUsingOriginalEpochHandshake() {
        val state = driving()
        val p = snapshot(1_003_000)
        val plan = state.plan(p, 1_061_000, 1_061_000)!!
        assertTrue(plan.suspend)
        assertFalse(plan.armed)
        assertFalse(plan.stop)
        state.ack(ControlAck(false,true,true,3,2,"Recovering",true,recovering = true), 1_070_000)
        val fresh = snapshot(1_071_000).copy(recoveryEpoch = 3)
        val recovery = state.plan(fresh, 1_071_001, 1_071_001)!!
        assertTrue(recovery.armed)
        assertFalse(recovery.suspend)
        state.ack(ControlAck(true,true,true,3,2,"Driving",true,recoveries = 1), 1_072_000)
        assertEquals(DrivePhase.DRIVING, state.view.phase)
        state.release(PauseCause.DISCONNECT_REQUESTED, 1_075_000)
        assertTrue(state.plan(fresh, 1_076_000, 1_076_000)!!.withoutInput)
        assertFalse(state.activateAt(1_076_500))
        state.close()
    }

    @Test fun generationTouchAndGyroFailuresWithdrawInput() {
        val generation = driving()
        val clock = 1_052_001L
        assertNull(generation.plan(snapshot(1_051_000, generation = 0), 1_052_000, 1_052_000))
        assertTrue(generation.plan(snapshot(1_052_000, generation = 0), 1_052_001, 1_052_001)!!.suspend)
        val touch = driving()
        repeat(2) { touch.suspendStaleTouch(clock) }
        assertEquals(DrivePhase.RECOVERING, touch.view.phase)
        val gyro = driving()
        assertTrue(gyro.plan(snapshot(1_050_000, gyro = true, sensor = 1_001_000), clock, clock)!!.suspend)
    }

}
