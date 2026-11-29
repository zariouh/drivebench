package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class AdaptivePedalIntegrationTest {
    private fun engine()=ControlEngine().apply {
        down(1,Role.STEER,100f,200f);move(1,138f,200f)
        down(2,Role.PEDALS,400f,200f)
    }
    @Test fun repeatedBidirectionalSweepsKeepTheSameAnchorPointerAndSteering() {
        val e=engine()
        repeat(30) {
            for(x in 0..120) {
                e.move(2,400f-x,80f)
                val p=e.output();assertEquals(.5f,p.steering,0f)
                assertFalse(p.throttle>0f && p.brake>0f)
            }
            for(x in 120 downTo 0)e.move(2,400f-x,80f)
            assertEquals(1f,e.output().throttle,0f);assertFalse(e.throttleNeedsNeutral())
            val contact=e.contacts.first { it.id==2 }
            assertEquals(400f,contact.originX,0f);assertEquals(200f,contact.originY,0f)
        }
        assertTrue(e.contactResets.isEmpty());assertEquals(listOf(1,2),e.contacts.map { it.id })
    }
    @Test fun pedalCalibrationDoesNotChangeExistingSteeringOrLegacyTravel() {
        val e=engine();val steer=e.output().steering
        e.pedalSettings=AdaptivePedalSettings(170f,65f,2f)
        e.move(2,350f,30f)
        assertEquals(steer,e.output().steering,0f);assertEquals(76f,e.travel,0f)
    }
    @Test fun crossingTheLeftPadDoesNotReassignThePedalPointerToSteering() {
        val e=engine();e.move(2,20f,80f)
        assertEquals(.5f,e.output().steering,0f);assertEquals(1f,e.output().brake,0f)
        assertEquals(Role.PEDALS,e.contacts.first { it.id==2 }.role)
        e.move(2,400f,80f);assertEquals(1f,e.output().throttle,0f)
    }
    @Test fun drawingAndReadoutSamplingCannotAdvanceOrLatchPedalState() {
        val e=engine();e.move(2,380f,80f);val expected=e.output()
        repeat(200) {
            assertEquals(expected,e.output())
            assertEquals(expected,ControlRenderState.capture(e,false,800,400).controls)
        }
        e.move(2,280f,80f);assertEquals(1f,e.output().brake,0f)
        e.move(2,400f,80f);assertEquals(1f,e.output().throttle,0f)
    }
    @Test fun fingerReleaseRemovesOnlyItsOwnPedalAndCancellationStillZerosEverything() {
        val e=engine();e.move(2,280f,80f);e.up(2)
        assertEquals(Controls(steering=.5f),e.output())
        e.releaseAll("Android ACTION_CANCEL");assertEquals(Controls(),e.output())
        e.move(2,400f,80f);assertEquals(Controls(),e.output())
    }
    @Test fun stopAndNewManualGenerationNeverRestoreOldPedalInput() {
        val e=engine();e.move(2,280f,80f);e.setPaused(true)
        assertEquals(Controls(),e.output());assertTrue(e.contacts.isEmpty())
        e.setPaused(false);e.bindSession(true,2)
        e.move(2,400f,80f);assertEquals(Controls(),e.output())
    }
}
