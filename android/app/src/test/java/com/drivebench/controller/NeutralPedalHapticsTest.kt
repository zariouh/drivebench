package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class NeutralPedalHapticsTest {
    private val e=ControlEngine()
    private val input=TouchInputDispatcher(e) { x,_ -> if(x<250f)Role.STEER else Role.PEDALS }
    private var pulses=0
    private var invalidations=0
    private var time=0L
    private val h=NeutralPedalHaptics({pulses++},{invalidations++})
    private fun event(action: TouchAction,index: Int,vararg points: TouchPointer,fresh: Boolean=true) {
        input.dispatch(action,index,points.toList(),fresh);time+=100
        if(fresh && action in listOf(TouchAction.DOWN,TouchAction.POINTER_DOWN,TouchAction.MOVE,TouchAction.POINTER_UP))
            h.position(e,e.output(),true,time)
        h.synchronize(e,true)
    }
    private fun down()=event(TouchAction.DOWN,0,TouchPointer(22,400f,200f))
    private fun move(x: Float)=event(TouchAction.MOVE,0,TouchPointer(22,x,80f))
    @Test fun liftCancelAndNewContactWithReusedIdStaySilent() {
        for(action in listOf(TouchAction.UP,TouchAction.CANCEL,TouchAction.OUTSIDE)) {
            down();move(400f)
            event(action,0,TouchPointer(22,365f,80f))
            assertEquals(0,pulses)
            down();move(365f);assertEquals(0,pulses)
        }
    }
    @Test fun steeringReleaseCanConsumeRealPedalMovementWithoutResettingItsHaptics() {
        down();move(400f)
        event(TouchAction.POINTER_DOWN,0,TouchPointer(9,100f,200f),TouchPointer(22,400f,80f))
        event(TouchAction.POINTER_UP,0,TouchPointer(9,138f,200f),TouchPointer(22,365f,80f))
        assertEquals(1,pulses);assertEquals(listOf(22),e.contacts.map { it.id })
        move(280f);assertEquals(1,pulses);move(365f);assertEquals(2,pulses)
    }
    @Test fun stalePositionsAndRenderReadsNeverProduceFeedback() {
        down();move(400f)
        event(TouchAction.MOVE,0,TouchPointer(22,365f,80f),fresh=false)
        repeat(200) { h.synchronize(e,true);ControlRenderState.capture(e,false,800,400) }
        assertEquals(0,pulses);move(365f);assertEquals(1,pulses)
        repeat(200) { h.synchronize(e,true) };assertEquals(1,pulses)
    }
    @Test fun newStreamSameIdAndModeFocusStopResetsInvalidateQuietly() {
        down();move(400f);down();move(365f);assertEquals(0,pulses)
        move(400f);h.synchronize(e,false);h.position(e,Controls(),false,time+100);assertEquals(0,pulses)
        h.synchronize(e,true);move(365f);assertEquals(0,pulses)
        move(400f);e.setPaused(true);h.synchronize(e,true);assertEquals(0,pulses)
        e.setPaused(false);e.setMode(DrivingMode.GYRO);e.gyroReady=true
        e.down(2,Role.THROTTLE,400f,200f);e.move(2,400f,124f)
        h.position(e,e.output(),true,time+200);assertEquals(0,pulses)
        assertTrue(invalidations>0)
    }
    @Test fun hapticObservationCannotChangePedalSteeringOrContactValues() {
        down();event(TouchAction.POINTER_DOWN,1,TouchPointer(22,400f,200f),TouchPointer(9,100f,200f))
        repeat(1000) { i ->
            e.move(9,138f,200f);e.move(22,400f-(i%150),80f)
            val before=e.output();val contacts=e.contacts.map { it.copy() };val resets=e.contactResets
            h.position(e,before,true,1000L+i*100)
            assertEquals(before,e.output());assertEquals(contacts,e.contacts);assertEquals(resets,e.contactResets)
            assertEquals(.5f,e.output().steering,0f)
        }
        assertTrue(pulses>0)
    }
    @Test fun queuedNotchIsDiscardedOnLiftOrCancellationBeforeTheWorkerRuns() {
        for(action in listOf(TouchAction.UP,TouchAction.CANCEL,TouchAction.OUTSIDE)) {
            val engine=ControlEngine();val tasks=ArrayDeque<Runnable>();var motorPulses=0
            val queue=HapticPulseQueue({100L},{tasks.addLast(it);true},{valid->if(valid())motorPulses++})
            val observer=NeutralPedalHaptics({queue.request()},{queue.invalidate()})
            val router=TouchInputDispatcher(engine) { _,_->Role.PEDALS }
            router.dispatch(TouchAction.DOWN,0,listOf(TouchPointer(22,400f,200f)))
            observer.position(engine,engine.output(),true,0)
            engine.move(22,400f,80f);observer.position(engine,engine.output(),true,10)
            engine.move(22,365f,80f);observer.position(engine,engine.output(),true,100)
            assertEquals(1,tasks.size);assertEquals(0,motorPulses)
            router.dispatch(action,0,listOf(TouchPointer(22,365f,80f)))
            observer.synchronize(engine,true)
            while(tasks.isNotEmpty())tasks.removeFirst().run()
            assertEquals(0,motorPulses);assertEquals(Controls(),engine.output())
        }
    }
}
