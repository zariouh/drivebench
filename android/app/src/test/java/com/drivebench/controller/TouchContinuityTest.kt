package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class TouchContinuityTest {
    @Test fun brakeToThrottleDuringRecoveryPublishesCurrentPedalsWithTheSameContact() {
        val (s,e)=driving()
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true),1_100_000)
        e.bindSession(s.view.phase.hasIntent,s.view.armGeneration)
        e.move(2,180f,0f);assertEquals(1f,e.output().brake,0f)
        e.move(2,300f,0f)
        val p=snapshot(s,e,1_116_000)
        assertTrue(s.plan(p,1_117_000,1_117_000)!!.armed)
        assertTrue(p.controls.throttle>0f);assertEquals(0f,p.controls.brake,0f)
        s.ack(ControlAck(true,true,true,3,1,"Driving",true,recoveries=1),1_120_000)
        e.bindSession(s.view.phase.hasIntent,s.view.armGeneration)
        assertEquals(p.controls,e.output());assertEquals(listOf(1,2),e.contacts.map { it.id })
        assertTrue(e.contactResets.isEmpty())
    }
    private fun driving(): Pair<SessionCoordinator,ControlEngine> {
        val s=SessionCoordinator(PauseHistory());s.connected()
        s.ack(ControlAck(false,true,true,1,0,"Ready",true),1_000_000)
        s.sending(1,SendPlan(1,false,false),1_000_000);s.feedback(1,0,1_000_000)
        assertTrue(s.arm(false,true,1_001_000))
        s.ack(ControlAck(true,true,true,2,1,"Driving",true),1_002_000)
        val engine=ControlEngine();engine.bindSession(s.view.phase.hasIntent,s.view.armGeneration)
        engine.down(1,Role.STEER,100f,100f);engine.move(1,140f,100f)
        engine.down(2,Role.PEDALS,300f,100f);engine.move(2,300f,0f)
        return s to engine
    }
    private fun snapshot(s: SessionCoordinator,e: ControlEngine,now: Long)=
        PhoneSnapshot(e.output(),now,now,now,false,true,s.view.armGeneration,true,DisabledReason.NONE,s.view.epoch)
    @Test fun repeatedRecoveryKeepsBothPointerIdsOriginsAndOutputWithoutNewDown() {
        val (s,e)=driving();val controls=e.output();val contacts=e.contacts
        repeat(20) { i ->
            val now=1_100_000L+i*300_000;val epoch=3L+i
            s.ack(ControlAck(false,true,true,epoch,1,"Recovering",true,true,i.toLong()),now)
            e.bindSession(s.view.phase.hasIntent,s.view.armGeneration)
            assertEquals(controls,e.output());assertEquals(contacts,e.contacts)
            assertTrue(s.plan(snapshot(s,e,now+16_000),now+17_000,now+17_000)!!.armed)
            s.ack(ControlAck(true,true,true,epoch,1,"Driving",true,recoveries=i+1L),now+20_000)
            e.bindSession(s.view.phase.hasIntent,s.view.armGeneration)
            assertEquals(contacts,e.contacts);assertEquals(controls,e.output());assertTrue(e.contactResets.isEmpty())
        }
    }
    @Test fun fingerUpDuringRecoveryProducesReleasedThrottleWithoutAnotherPress() {
        val (s,e)=driving()
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true),1_100_000)
        e.bindSession(s.view.phase.hasIntent,s.view.armGeneration);e.up(2)
        val p=snapshot(s,e,1_116_000)
        assertTrue(s.plan(p,1_117_000,1_117_000)!!.armed);assertEquals(0f,p.controls.throttle,0f)
        assertTrue(p.controls.steering>0);assertEquals(listOf(1),e.contacts.map { it.id })
        s.ack(ControlAck(true,true,true,3,1,"Driving",true,recoveries=1),1_120_000)
        e.bindSession(s.view.phase.hasIntent,s.view.armGeneration)
        assertEquals(0f,e.output().throttle,0f);assertTrue(e.output().steering>0)
    }
    @Test fun stopDuringRecoveryClearsContactsAndLateGrantCannotRestoreThem() {
        val (s,e)=driving()
        s.ack(ControlAck(false,true,true,3,1,"Recovering",true,true),1_100_000)
        s.stop(PauseCause.STOP_BUTTON,1_110_000);e.bindSession(s.view.phase.hasIntent,s.view.armGeneration)
        assertTrue(e.contacts.isEmpty());assertEquals(Controls(),e.output())
        s.ack(ControlAck(true,true,true,3,1,"Driving",true,recoveries=1),1_120_000)
        e.bindSession(s.view.phase.hasIntent,s.view.armGeneration)
        assertEquals(DrivePhase.STOP_PENDING,s.view.phase);assertTrue(e.contacts.isEmpty())
    }
    @Test fun redundantUnpauseDoesNotDiscardAnExistingGesture() {
        val (_,e)=driving();val contacts=e.contacts;val controls=e.output()
        e.setPaused(false);assertEquals(contacts,e.contacts);assertEquals(controls,e.output())
    }
    @Test fun realCancellationRemainsAuthoritativeAndResetHistoryIsBounded() {
        val e=ControlEngine()
        repeat(12) { e.down(it,Role.PEDALS,100f,100f);e.releaseAll("Android ACTION_CANCEL") }
        assertTrue(e.contacts.isEmpty());assertEquals(8,e.contactResets.size)
        assertEquals(12L,e.contactResets.last().sequence);assertEquals("Android ACTION_CANCEL",e.contactResets.last().reason)
    }
}
