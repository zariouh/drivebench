package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class PedalVibrationPreferenceTest {
    private val engine=ControlEngine()
    private var pulses=0
    private var clears=0
    private val h=NeutralPedalHaptics({pulses++},{clears++})
    private fun sample(inward: Float,time: Long) {
        engine.move(22,400f-inward,80f);h.position(engine,engine.output(),true,time)
    }
    private fun down() { engine.down(22,Role.PEDALS,400f,200f) }
    @Test fun defaultPreservesEnabledPedalNotch() {
        assertTrue(h.enabled);down();sample(0f,0);sample(35f,100)
        assertEquals(1,pulses)
    }
    @Test fun disabledSettingSuppressesAllNotchesWithoutChangingPedals() {
        h.enabled=false;down()
        for((i,x) in listOf(0f,35f,120f,35f,0f).withIndex()) {
            engine.move(22,400f-x,80f);val expected=engine.output()
            h.position(engine,expected,true,i*100L);assertEquals(expected,engine.output())
        }
        assertEquals(0,pulses);assertTrue(engine.contacts.isNotEmpty())
    }
    @Test fun disablingClearsPendingFeedbackAndReenablingIsSilentUntilANewCrossing() {
        val tasks=ArrayDeque<Runnable>();var motor=0
        val queue=HapticPulseQueue({100L},{tasks.addLast(it);true},{valid->if(valid())motor++})
        val observer=NeutralPedalHaptics({queue.request()},{queue.invalidate()})
        down();engine.move(22,400f,80f);observer.position(engine,engine.output(),true,0)
        engine.move(22,365f,80f);observer.position(engine,engine.output(),true,100)
        assertEquals(1,tasks.size);observer.enabled=false;tasks.removeFirst().run();assertEquals(0,motor)
        observer.enabled=true;observer.position(engine,engine.output(),true,200);assertTrue(tasks.isEmpty())
        engine.move(22,280f,80f);observer.position(engine,engine.output(),true,300)
        engine.move(22,365f,80f);observer.position(engine,engine.output(),true,400)
        tasks.removeFirst().run();assertEquals(1,motor)
    }
    @Test fun repeatedEnabledUpdatesDoNotResetAnActiveGesture() {
        down();sample(0f,0);val count=clears
        repeat(100) { h.enabled=true;h.synchronize(engine,true) }
        assertEquals(count,clears);sample(35f,100);assertEquals(1,pulses)
    }
}
