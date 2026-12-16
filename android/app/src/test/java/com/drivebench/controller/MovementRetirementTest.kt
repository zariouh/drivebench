package com.drivebench.controller

import java.nio.ByteBuffer
import java.nio.ByteOrder
import org.junit.Assert.*
import org.junit.Test

/** Deterministic cut points between publication, planInto, HMAC and sending. */
class MovementRetirementTest {
    private val t = 1_010_000L
    private val key = ByteArray(32) { it.toByte() }

    private fun driving(truck: Boolean, gyro: Boolean = false): SessionCoordinator {
        val s = SessionCoordinator(PauseHistory())
        s.connected(postureSupported = true, movementAuthority = Any())
        s.ack(ControlAck(false,true,true,1,0,"Ready",true), t-10_000)
        assertTrue(s.sending(1, SendPlan(1,false,false), t-10_000))
        s.feedback(1,0,t-10_000)
        val proof = PhoneSnapshot(producedUs=t-9000, steeringUs=t-9000, sensorUs=t-9000,
            gyro=gyro, gyroPoseNeutral=gyro, disabledReason=DisabledReason.ENGINE_PAUSED,
            recoveryEpoch=1, movementAuthority=s.view.movementAuthority)
        s.plan(proof,t-9000,t-10000)
        assertEquals("arm",s.command().name)
        s.ack(ControlAck(true,true,true,2,1,"Driving",true), t-8000)
        s.useDigital(truck,t-7000)
        return s
    }

    private fun sample(s: SessionCoordinator, at: Long, controls: Controls = Controls(.5f,0f,.6f)) =
        s.drivingSample(at).copy(controls=controls, movementAuthority=s.view.movementAuthority)

    private fun horn(s: SessionCoordinator, p: PhoneSnapshot) {
        s.publishDigital(p)
        val at = p.producedUs + 1
        assertNotEquals(0L,s.digitalDown(XboxKey.LB,DigitalGesture.HOLD,at,at))
    }

    private fun encode(p: PhoneSnapshot, plan: SendPlan, seq: Long, at: Long, buttons: Boolean = true): ByteBuffer {
        val encoder = LanWire.InputEncoder(LanWire.PacketMac(key), buttons,
            if (plan.extended) plan.digitalStorage else null)
        encoder.encode(1,seq,plan.epoch,p,at,plan.armed,plan.stop,plan.suspend,
            plan.buttonInteractive,if (plan.extended) 0L else plan.gameTapUs,plan.postureProof)
        val bytes = encoder.bytes
        assertTrue(LanWire.authentic(bytes,bytes.size-16,key))
        return ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN).also {
            assertEquals(seq,it.getLong(16))
            assertEquals(at,it.getLong(24))
        }
    }

    @Test fun modalBeforeOrAfterAuthenticationRejectsOldAxesAndAllowsRealNeutral() {
        for (version in listOf(1,4,5)) for (brake in listOf(false,true)) for (before in listOf(false,true)) {
            val s = driving(version == 5)
            val engine = ControlEngine()
            engine.bindConnection(s.view)
            assertTrue(engine.down(1,Role.STEER,0f,0f))
            assertTrue(engine.down(2,Role.PEDALS,400f,200f))
            engine.move(1,40f,0f)
            engine.move(2,400f,80f)
            if (brake) engine.move(2,280f,80f)
            val old = engine.inputForSession(s.view,t,t,0,true)!!
            if (version == 5) horn(s,old)
            val scratch = SendPlan(0,false,false)
            val plan = s.planInto(scratch,old,t+2,t)!!
            if (before) s.withdrawForModal(t+3)
            val bytes = encode(old,plan,2,t+2,version != 1)
            assertEquals(version,bytes[4].toInt())
            assertTrue(bytes.getShort(48)>0 && bytes.getShort(if (brake) 56 else 58).toInt()!=0)
            if (version == 5) assertEquals(XboxKey.LB.bit,bytes.getShort(72).toInt())
            if (!before) s.withdrawForModal(t+3)
            assertNull(s.plan(old,t+4,t))
            engine.releaseAll("Control Center opened")
            val neutral = engine.inputForSession(s.view,t+5,t+5,0,true)!!
            assertEquals(Controls.NEUTRAL,neutral.controls)
            assertFalse(s.sending(2,plan,t+2,t+6))
            assertFalse(plan.reencode)
            val next = s.planInto(scratch,neutral,t+7,t)!!
            assertTrue(next.armed && !next.extended)
            val cleared = encode(neutral,next,3,t+7,version != 1)
            for (offset in listOf(48,56,58)) assertEquals(0,cleared.getShort(offset).toInt())
            assertTrue(s.sending(3,next,t+7))
            assertTrue(engine.down(3,Role.STEER,0f,0f))
            engine.move(3,40f,0f)
            val fresh = engine.inputForSession(s.view,t+8,t+8,0,true)!!
            assertTrue(fresh.controls.steering > 0)
            assertTrue(s.sending(4,s.plan(fresh,t+8,t)!!,t+8))
        }
    }

    @Test fun retirementDuringDigitalCorrectionCannotFallBackWithOldAxes() {
        for (page in listOf(true,false)) {
            val s = driving(true)
            val old = sample(s,t)
            horn(s,old)
            val plan = s.plan(old,t+2,t)!!
            encode(old,plan,2,t+2)
            s.cancelDigital(t+3,if (page) null else XboxKey.LB)
            assertFalse(s.sending(2,plan,t+2,t+4))
            assertTrue(plan.reencode)
            assertEquals(!page,plan.extended)
            s.withdrawForModal(t+5)
            val corrected = encode(old,plan,2,t+2)
            assertEquals(if (page) 4 else 5,corrected[4].toInt())
            val fresh = sample(s,t+6)
            horn(s,fresh)
            assertFalse(s.sending(2,plan,t+2,t+8))
            assertFalse(plan.reencode)
            val next = s.plan(fresh,t+9,t)!!
            assertEquals(XboxKey.LB.bit,next.digitalStorage.held)
            assertTrue(s.sending(3,next,t+9))
        }
    }

    @Test fun delayedCaptureRapidReentryAndFrozenOwner() {
        val s = driving(true)
        val first = sample(s,t)
        horn(s,first)
        s.withdrawForModal(t+2)
        val neutral = sample(s,t+3,Controls.NEUTRAL)
        val prepared = s.plan(neutral,t+3,t)!!
        s.withdrawForModal(t+4)
        assertFalse(s.sending(2,prepared,t+3))
        val fresh = sample(s,t+60_000)
        horn(s,fresh)
        assertNull(s.planInto(SendPlan(0,false,false),first,t+60_002,t+60_002) { fresh })
        val latest = s.plan(fresh,t+60_002,t+60_002)!!
        assertTrue(latest.armed && latest.extended)
        assertTrue(s.sending(3,latest,t+60_002))
        s.withdrawForModal(t+60_003)
        assertNull(s.plan(fresh,t+110_000,t+110_000))
        assertTrue(s.plan(fresh,t+110_001,t+110_001)!!.suspend)
    }

    @Test fun pageOnlyAndOrdinaryUpdatesKeepThePreparedMovementUntilCommit() {
        val s = driving(true)
        repeat(2) { page ->
            val at = t + page*1000
            val p = sample(s,at)
            horn(s,p)
            val plan = s.plan(p,at+2,at)!!
            val seq = 2L+page
            encode(p,plan,seq,at+2)
            s.cancelDigital(at+3)
            assertFalse(s.sending(seq,plan,at+2,at+4))
            assertTrue(plan.reencode && !plan.extended)
            val corrected = encode(p,plan,seq,at+2)
            assertTrue(corrected.getShort(58).toInt()!=0)
            repeat(5) { s.publishDigital(sample(s,at+5+it,Controls.NEUTRAL)) }
            assertTrue(s.sending(seq,plan,at+2,at+10))
        }
        // Both handoffs already won. Retirement cannot recall either datagram.
        s.withdrawForModal(t+2000)
    }

    @Test fun realPublicationsAndAcknowledgementsKeepActiveAuthority() {
        for (gyro in listOf(false,true)) {
            val s = driving(false,gyro)
            val engine = ControlEngine()
            engine.setMode(if (gyro) DrivingMode.GYRO else DrivingMode.TOUCH)
            engine.bindConnection(s.view)
            if (gyro) {
                engine.gyroReady = true
                engine.gyroSteering = .5f
            } else {
                assertTrue(engine.down(1,Role.STEER,0f,0f))
                engine.move(1,40f,0f)
            }
            assertTrue(engine.down(2,if (gyro) Role.THROTTLE else Role.PEDALS,400f,200f))
            engine.move(2,400f,100f)
            fun publish(at: Long) = engine.inputForSession(s.view,at,at,at,true)!!
            val first = publish(t)
            val plan = s.plan(first,t,t)!!
            val bytes = encode(first,plan,2,t)
            assertTrue(bytes.getShort(48)>0 && bytes.getShort(58).toInt()!=0)
            engine.move(2,400f,160f)
            assertSame(first.movementAuthority,publish(t+1).movementAuthority)
            engine.up(2)
            val released = publish(t+2)
            assertEquals(0f,released.controls.throttle,0f)
            s.ack(ControlAck(true,true,true,2,1,"Driving",true),t+3)
            assertTrue(s.sending(2,plan,t))
            assertTrue(s.sending(3,s.plan(released,t+4,t)!!,t+4))
            s.withdrawForModal(t+5)
            s.ack(ControlAck(true,true,true,2,1,"Driving",true),t+6)
            assertNull(s.plan(first,t+7,t))
        }
    }

    @Test fun focusPostureEpochAndReplacementStillRejectPreparedPlans() {
        for (boundary in listOf("focus","posture","replacement","epoch")) {
            val s = driving(false,boundary=="posture")
            val old = sample(s,t).copy(gyro=boundary=="posture",sensorUs=t)
            val p = s.plan(old,t,t)!!
            assertTrue(p.armed)
            when (boundary) {
                "focus" -> s.setInteractive(false,t+1)
                "posture" -> s.suspendGyroPosture(t+1)
                "replacement" -> {
                    s.close(t+1)
                    val successor = driving(false)
                    assertNull(successor.plan(old,t+2,t))
                    assertFalse(successor.sending(2,p,t))
                }
                "epoch" -> s.ack(ControlAck(false,true,true,3,1,"Recovering",true,recovering=true),t+1)
            }
            assertFalse(s.sending(2,p,t))
        }
    }
    @Test fun truckPagesKeepRealBrakingAndGyroAuthority() {
        for (gyro in listOf(false, true)) {
            val s = driving(true, gyro)
            val engine = ControlEngine()
            engine.setMode(if (gyro) DrivingMode.GYRO else DrivingMode.TOUCH)
            engine.bindConnection(s.view)
            if (gyro) {
                engine.gyroReady = true
                engine.gyroSteering = .5f
            } else {
                assertTrue(engine.down(1, Role.STEER, 0f, 0f))
                engine.move(1, 40f, 0f)
            }
            assertTrue(engine.down(2, if (gyro) Role.BRAKE else Role.PEDALS, 400f, 200f))
            engine.move(2, 280f, 80f)
            val sample = engine.inputForSession(s.view, t, t, t, true)!!
            horn(s, sample)
            repeat(2) { s.changeTruckPage(t+2+it) }
            val plan = s.plan(sample, t+4, t)!!
            val bytes = encode(sample, plan, 2, t+4)
            assertEquals(sample.controls, engine.output())
            assertSame(sample.movementAuthority, s.view.movementAuthority)
            assertTrue(bytes.getShort(48) > 0 && bytes.getShort(56).toInt() != 0)
            assertEquals(0, bytes.getShort(58).toInt())
            assertTrue(plan.extended && plan.digitalStorage.held == 0)
            assertTrue(s.sending(2, plan, t+4))
        }
    }
}
