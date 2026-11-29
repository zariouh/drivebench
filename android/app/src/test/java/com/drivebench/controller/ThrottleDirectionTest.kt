package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class ThrottleDirectionTest {
    private val settings=AdaptivePedalSettings()
    private fun y(direction: ThrottleDirection,pressure: Float,origin: Float=200f)=
        if(direction==ThrottleDirection.UP) origin-pressure else origin+pressure
    private fun engine(direction: ThrottleDirection)=ControlEngine().apply { throttleDirection=direction }

    @Test fun oldMissingAndInvalidPreferencesDefaultToUp() {
        assertEquals(ThrottleDirection.UP,ControlEngine().throttleDirection)
        for(value in listOf(null,"",false,1,"down","UNKNOWN")) assertEquals(ThrottleDirection.UP,ThrottleDirection.fromStored(value))
        for(direction in ThrottleDirection.entries) assertEquals(direction,ThrottleDirection.fromStored(direction.name))
    }
    @Test fun reversedCoordinatesMatchAllIndependentLabReferenceVectors() {
        val lines=javaClass.getResourceAsStream("/adaptive2d-reference.tsv")!!.bufferedReader().use { it.readLines().drop(1).filter(String::isNotBlank) }
        assertEquals(756,lines.size)
        for(line in lines) {
            val v=line.split('\t').map(String::toFloat)
            val p=AdaptivePedalMapper.map(v[3],-v[4],AdaptivePedalSettings(v[0],v[1],v[2]),ThrottleDirection.DOWN)
            assertEquals(line,v[5],p.throttle,.00003f);assertEquals(line,v[6],p.brake,.00003f)
        }
    }
    @Test fun eachDirectionProgressivelyAcceleratesAndDecelerates() {
        for(direction in ThrottleDirection.entries) {
            val e=engine(direction);e.down(22,Role.PEDALS,400f,200f)
            var previous=0f
            for(distance in 0..120) {
                e.move(22,400f,y(direction,distance.toFloat()))
                val p=e.output();assertTrue(p.throttle>=previous);assertEquals(0f,p.brake,0f);previous=p.throttle
            }
            assertEquals(1f,previous,0f)
            for(distance in 120 downTo 0) {
                e.move(22,400f,y(direction,distance.toFloat()))
                val p=e.output();assertTrue(p.throttle<=previous);previous=p.throttle
            }
            assertEquals(Controls(),e.output())
        }
    }
    @Test fun movingInTheOppositeDirectionCannotAccelerate() {
        for(direction in ThrottleDirection.entries) for(distance in 1..200) {
            val wrong=if(direction==ThrottleDirection.UP) -distance.toFloat() else distance.toFloat()
            val p=AdaptivePedalMapper.map(0f,wrong,settings,direction)
            assertEquals(PedalValues(),p)
        }
    }
    @Test fun brakeAndNeutralGeometryRemainIdenticalAcrossBothDirections() {
        for(x in -20..200 step 5) for(vertical in -200..200 step 5) {
            val up=AdaptivePedalMapper.map(x.toFloat(),vertical.toFloat(),settings,ThrottleDirection.UP)
            val down=AdaptivePedalMapper.map(x.toFloat(),vertical.toFloat(),settings,ThrottleDirection.DOWN)
            assertEquals(up.brake,down.brake,0f)
            if(x.toFloat() in 33f..37f) { assertEquals(PedalValues(),up);assertEquals(PedalValues(),down) }
        }
    }
    @Test fun everyDirectionProducesFiniteBoundedExclusivePedals() {
        for(s in listOf(settings,AdaptivePedalSettings(70f,65f,2f),AdaptivePedalSettings(170f,15f,1.5f)))
            for(direction in ThrottleDirection.entries) for(x in -20..200 step 5) for(vertical in -200..200 step 5) {
                val p=AdaptivePedalMapper.map(x.toFloat(),vertical.toFloat(),s,direction)
                assertTrue(p.throttle.isFinite() && p.brake.isFinite())
                assertTrue(p.throttle in 0f..1f && p.brake in 0f..1f)
                assertFalse(p.throttle>0f && p.brake>0f)
            }
    }
    @Test fun invalidCoordinatesAreNeutralInBothModes() {
        for(direction in ThrottleDirection.entries) for(bad in listOf(Float.NaN,Float.POSITIVE_INFINITY,Float.NEGATIVE_INFINITY)) {
            assertEquals(PedalValues(),AdaptivePedalMapper.map(bad,100f,settings,direction))
            assertEquals(PedalValues(),AdaptivePedalMapper.map(100f,bad,settings,direction))
        }
    }
    @Test fun uninterruptedPedalTransitionsKeepTheOriginalAnchorAndSteering() {
        for(direction in ThrottleDirection.entries) {
            val e=engine(direction);e.down(9,Role.STEER,100f,200f);e.move(9,138f,200f)
            e.down(22,Role.PEDALS,400f,200f);val contact=e.contacts.first { it.id==22 }
            repeat(100) {
                for((x,throttle,brake) in listOf(Triple(0f,1f,0f),Triple(35f,0f,0f),Triple(120f,0f,1f),Triple(35f,0f,0f),Triple(0f,1f,0f))) {
                    e.move(22,400f-x,y(direction,120f))
                    assertEquals(Controls(.5f,brake,throttle),e.output())
                    assertSame(contact,e.contacts.first { it.id==22 })
                }
            }
            assertEquals(400f,contact.originX,0f);assertEquals(200f,contact.originY,0f)
            assertTrue(e.contactResets.isEmpty())
        }
    }
    @Test fun brakeToThrottleReturnUsesCurrentVerticalPositionWithoutASpike() {
        for(direction in ThrottleDirection.entries) {
            val e=engine(direction);e.down(22,Role.PEDALS,400f,200f)
            e.move(22,280f,y(direction,120f));assertEquals(1f,e.output().brake,0f)
            e.move(22,280f,y(direction,5f));assertEquals(0f,e.output().throttle,0f)
            e.move(22,400f,y(direction,5f));assertEquals(Controls(),e.output())
            e.move(22,400f,y(direction,62.5f));assertEquals(.5f,e.output().throttle,.000001f)
        }
    }
    @Test fun directionChangeReleasesActivePedalsButKeepsSteering() {
        for(direction in ThrottleDirection.entries) for(inward in listOf(0f,120f)) {
            val e=engine(direction);e.down(9,Role.STEER,100f,200f);e.move(9,138f,200f)
            e.down(22,Role.PEDALS,400f,200f);e.move(22,400f-inward,y(direction,120f))
            val steering=e.contacts.first { it.id==9 }
            e.throttleDirection=if(direction==ThrottleDirection.UP) ThrottleDirection.DOWN else ThrottleDirection.UP
            assertEquals(Controls(steering=.5f),e.output());assertEquals(listOf(9),e.contacts.map { it.id })
            assertSame(steering,e.contacts.single());e.move(22,400f,400f);assertEquals(Controls(steering=.5f),e.output())
        }
    }
    @Test fun repeatingTheSelectedPreferenceDoesNotResetAnActiveContact() {
        for(direction in ThrottleDirection.entries) {
            val e=engine(direction);e.down(22,Role.PEDALS,400f,200f);e.move(22,400f,y(direction,120f))
            val contact=e.contacts.single();repeat(100) { e.throttleDirection=direction }
            assertSame(contact,e.contacts.single());assertEquals(1f,e.output().throttle,0f)
        }
    }
    @Test fun heldPointerMovesCannotReacquireAfterChangingDirection() {
        val e=ControlEngine();val router=TouchInputDispatcher(e) { _,_->Role.PEDALS }
        router.dispatch(TouchAction.DOWN,0,listOf(TouchPointer(22,400f,200f)))
        router.dispatch(TouchAction.MOVE,0,listOf(TouchPointer(22,400f,80f)));assertEquals(1f,e.output().throttle,0f)
        e.throttleDirection=ThrottleDirection.DOWN
        repeat(100) { router.dispatch(TouchAction.MOVE,0,listOf(TouchPointer(22,280f,400f)));assertEquals(Controls(),e.output()) }
        router.dispatch(TouchAction.UP,0,listOf(TouchPointer(22,280f,400f)))
        router.dispatch(TouchAction.DOWN,0,listOf(TouchPointer(22,400f,20f)))
        assertEquals(Controls(),e.output())
        router.dispatch(TouchAction.MOVE,0,listOf(TouchPointer(22,400f,140f)));assertEquals(1f,e.output().throttle,0f)
    }
    @Test fun oldPointerReleaseCannotInterruptAFreshPedalThumb() {
        val e=ControlEngine();val router=TouchInputDispatcher(e) { x,_->if(x<250f) Role.STEER else Role.PEDALS }
        val steer=TouchPointer(9,100f,200f);val old=TouchPointer(22,400f,80f)
        router.dispatch(TouchAction.DOWN,0,listOf(steer));router.dispatch(TouchAction.POINTER_DOWN,1,listOf(steer,old))
        e.throttleDirection=ThrottleDirection.DOWN
        router.dispatch(TouchAction.POINTER_DOWN,2,listOf(steer,old,TouchPointer(23,400f,20f)))
        router.dispatch(TouchAction.MOVE,0,listOf(steer,old,TouchPointer(23,400f,140f)));assertEquals(1f,e.output().throttle,0f)
        router.dispatch(TouchAction.POINTER_UP,1,listOf(steer,old,TouchPointer(23,400f,140f)))
        assertEquals(1f,e.output().throttle,0f);assertEquals(listOf(9,23),e.contacts.map { it.id })
    }
    @Test fun touchUpAndCancelReleaseBothDirections() {
        for(direction in ThrottleDirection.entries) for(action in listOf(TouchAction.UP,TouchAction.CANCEL,TouchAction.OUTSIDE)) {
            val e=engine(direction);val router=TouchInputDispatcher(e) { _,_->Role.PEDALS }
            router.dispatch(TouchAction.DOWN,0,listOf(TouchPointer(22,400f,200f)))
            router.dispatch(TouchAction.MOVE,0,listOf(TouchPointer(22,400f,y(direction,120f))))
            assertEquals(1f,e.output().throttle,0f)
            router.dispatch(action,0,listOf(TouchPointer(22,400f,y(direction,120f))),false)
            assertEquals(Controls(),e.output());assertTrue(e.contacts.isEmpty())
        }
    }
    @Test fun steeringThumbLiftDoesNotReleaseEitherPedalDirection() {
        for(direction in ThrottleDirection.entries) {
            val e=engine(direction);val router=TouchInputDispatcher(e) { x,_->if(x<250f) Role.STEER else Role.PEDALS }
            router.dispatch(TouchAction.DOWN,0,listOf(TouchPointer(9,100f,200f)))
            router.dispatch(TouchAction.POINTER_DOWN,1,listOf(TouchPointer(9,138f,200f),TouchPointer(22,400f,200f)))
            router.dispatch(TouchAction.POINTER_UP,0,listOf(TouchPointer(9,138f,200f),TouchPointer(22,400f,y(direction,120f))))
            assertEquals(Controls(throttle=1f),e.output());assertEquals(listOf(22),e.contacts.map { it.id })
        }
    }
    @Test fun neutralNotchesRepeatInBothDirectionsAndKeepTheLongHoldFix() {
        for(direction in ThrottleDirection.entries) {
            val e=engine(direction);var pulses=0;val h=NeutralPedalHaptics({pulses++},{})
            e.down(22,Role.PEDALS,400f,200f)
            fun position(x: Float,pressure: Float,time: Long) { e.move(22,400f-x,y(direction,pressure));h.position(e,e.output(),true,time) }
            position(0f,120f,0)
            repeat(20) { i ->
                val t=100L+i*400
                position(35f,120f,t);assertEquals(i*2+1,pulses)
                position(120f,120f,t+100);assertEquals(i*2+1,pulses)
                position(35f,120f,t+200);assertEquals(i*2+2,pulses)
                position(0f,120f,t+300);assertEquals(i*2+2,pulses)
            }
            repeat(100) { h.synchronize(e,true) }
            position(0f,0f,60000);assertEquals(40,pulses)
            position(35f,0f,60100);assertEquals(41,pulses)
            e.up(22);h.synchronize(e,true);assertEquals(41,pulses)
        }
    }
    @Test fun directionChangeInvalidatesQueuedHapticsWithoutANotch() {
        val e=ControlEngine();var motor=0;val tasks=ArrayDeque<Runnable>()
        val q=HapticPulseQueue({100L},{tasks.addLast(it);true},{current->if(current())motor++})
        val h=NeutralPedalHaptics({q.request()},{q.invalidate()})
        e.down(22,Role.PEDALS,400f,200f);e.move(22,400f,80f);h.position(e,e.output(),true,0)
        e.move(22,365f,80f);h.position(e,e.output(),true,100);assertEquals(1,tasks.size)
        e.throttleDirection=ThrottleDirection.DOWN;h.synchronize(e,true)
        tasks.removeFirst().run();assertEquals(0,motor);assertEquals(Controls(),e.output())
    }
    @Test fun gyroMappingAndHeldGyroContactsAreUnaffected() {
        val e=ControlEngine();e.setMode(DrivingMode.GYRO);e.gyroReady=true;e.gyroSteering=.4f
        e.down(22,Role.THROTTLE,400f,200f);e.move(22,400f,124f)
        val before=e.output();val contact=e.contacts.single()
        e.throttleDirection=ThrottleDirection.DOWN;assertEquals(before,e.output());assertSame(contact,e.contacts.single())
        e.down(9,Role.BRAKE,100f,200f);e.move(9,100f,124f);assertEquals(1f,e.output().brake,0f)
        assertEquals(0f,e.output().throttle,0f)
    }
    @Test fun detachedRenderStateCarriesDirectionWithoutChangingInputTimes() {
        val e=ControlEngine();val up=ControlRenderState.capture(e,false,800,400)
        e.throttleDirection=ThrottleDirection.DOWN;val down=ControlRenderState.capture(e,false,800,400)
        assertEquals(ThrottleDirection.UP,up.throttleDirection);assertEquals(ThrottleDirection.DOWN,down.throttleDirection)
        assertEquals(up.controls,down.controls);assertEquals(up.width,down.width);assertEquals(up.height,down.height)
    }
    @Test fun fullCalibratedTravelFitsWithAnAppropriateStartPointInBothModes() {
        for(direction in ThrottleDirection.entries) for(travel in listOf(70f,120f,170f)) {
            val origin=if(direction==ThrottleDirection.UP) 190f else 10f
            val target=y(direction,travel,origin);assertTrue(target in 0f..200f)
            val e=engine(direction);e.pedalSettings=settings.copy(travelDp=travel)
            e.down(22,Role.PEDALS,400f,origin);e.move(22,400f,target)
            assertEquals(Controls(throttle=1f),e.output())
        }
    }
}
