package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class NeutralCrossingHoldRegressionTest {
    private val settings=AdaptivePedalSettings()
    private fun sample(h: NeutralCrossingHaptics,x: Float,up: Float,time: Long,s: AdaptivePedalSettings=settings): Boolean {
        val p=AdaptivePedalMapper.map(x,up,s)
        return h.update(x,Controls(throttle=p.throttle,brake=p.brake),s,time)
    }
    @Test fun longThrottleHoldThenDiagonalCoastStillNotchesAtCrossover() {
        val h=NeutralCrossingHaptics()
        repeat(100) { assertFalse(sample(h,0f,120f,it*1000L)) }
        for((i,x) in listOf(0f,10f,20f,32f).withIndex()) assertFalse(sample(h,x,0f,100000L+i*100))
        assertTrue(sample(h,35f,0f,100500))
        assertFalse(sample(h,80f,0f,100600))
        assertTrue(sample(h,35f,0f,100700))
    }
    @Test fun floatingPointZeroImmediatelyBeforeTheBoundaryDoesNotDisarm() {
        val h=NeutralCrossingHaptics()
        val low=settings.crossoverDp-AdaptivePedalMapper.neutralHalfWidthDp
        val before=(1..1000).map { low-it/100000f }.first { x -> AdaptivePedalMapper.map(x,120f,settings).throttle==0f }
        assertTrue(before<low)
        assertFalse(sample(h,0f,120f,0));assertFalse(sample(h,before,120f,60000))
        assertTrue(sample(h,low,120f,60100))
    }
    @Test fun startingInCoastDoesNotManufactureAPreviousActivePedal() {
        val h=NeutralCrossingHaptics()
        repeat(100) { assertFalse(sample(h,0f,0f,it*1000L)) }
        assertFalse(sample(h,35f,0f,100000));assertFalse(sample(h,80f,0f,100100))
        assertTrue(sample(h,35f,0f,100200))
    }
    @Test fun aCoastingCrossingIsConsumedOnceWithoutNeutralJitterRepeats() {
        val h=NeutralCrossingHaptics()
        sample(h,0f,120f,0);assertFalse(sample(h,0f,0f,60000))
        assertTrue(sample(h,33f,0f,60100))
        repeat(100) { assertFalse(sample(h,if(it%2==0)32.6f else 35f,0f,60200L+it*100)) }
        assertFalse(sample(h,80f,0f,80000));assertTrue(sample(h,35f,0f,80100))
    }
    @Test fun lifecycleResetDiscardsTheRememberedSideDuringCoast() {
        val h=NeutralCrossingHaptics()
        sample(h,0f,120f,0);sample(h,0f,0f,60000);h.reset()
        assertFalse(sample(h,35f,0f,60100));assertFalse(sample(h,80f,0f,60200))
        assertTrue(sample(h,35f,0f,60300))
    }
    @Test fun coastingCrossingsRespectAllSupportedCalibrationExtremes() {
        for(s in listOf(AdaptivePedalSettings(70f,15f,1f),AdaptivePedalSettings(70f,65f,2f),AdaptivePedalSettings(170f,65f,1.5f))) {
            val h=NeutralCrossingHaptics()
            sample(h,0f,s.travelDp,0,s);assertFalse(sample(h,0f,0f,60000,s))
            assertTrue(sample(h,s.crossoverDp,0f,60300,s))
            assertFalse(sample(h,s.travelDp,0f,60400,s));assertTrue(sample(h,s.crossoverDp,0f,60500,s))
        }
    }
    @Test fun samePedalContactSurvivesLongCoastAndSteeringThumbLift() {
        val e=ControlEngine();var pulses=0
        val h=NeutralPedalHaptics({pulses++},{})
        e.down(22,Role.PEDALS,400f,200f);e.move(22,400f,80f);h.position(e,e.output(),true,0)
        repeat(1000) { h.synchronize(e,true) }
        e.move(22,400f,200f);h.position(e,e.output(),true,60000)
        e.down(9,Role.STEER,100f,200f);e.move(9,138f,200f);h.synchronize(e,true)
        e.up(9);h.synchronize(e,true)
        e.move(22,365f,200f);val before=e.output();h.position(e,before,true,60100)
        assertEquals(1,pulses);assertEquals(before,e.output());assertEquals(listOf(22),e.contacts.map { it.id })
        e.move(22,320f,200f);h.position(e,e.output(),true,60200)
        e.move(22,365f,200f);h.position(e,e.output(),true,60300);assertEquals(2,pulses)
    }
    @Test fun aNewPulseAfterLongIdleIsAgedFromTheCrossingNotTheThrottleHold() {
        var now=0L;var motor=0;val tasks=ArrayDeque<Runnable>()
        val q=HapticPulseQueue({now},{tasks.addLast(it);true},{current->if(current())motor++})
        now=600000;q.request();now++;tasks.removeFirst().run();assertEquals(1,motor)
        q.request();now+=41;tasks.removeFirst().run();assertEquals(1,motor)
    }
}
