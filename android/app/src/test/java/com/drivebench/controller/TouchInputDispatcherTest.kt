package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class TouchInputDispatcherTest {
    private val engine=ControlEngine()
    private val input=TouchInputDispatcher(engine) { x,_ -> if(x<250f) Role.STEER else Role.PEDALS }
    private fun p(id: Int,x: Float,y: Float)=TouchPointer(id,x,y)
    private fun send(action: TouchAction,index: Int,vararg points: TouchPointer,fresh: Boolean=true)=
        input.dispatch(action,index,points.toList(),fresh)
    private fun both() {
        send(TouchAction.DOWN,0,p(9,100f,200f))
        send(TouchAction.POINTER_DOWN,1,p(9,138f,200f),p(22,400f,200f))
        send(TouchAction.MOVE,0,p(22,400f,80f),p(9,138f,200f))
    }
    @Test fun bothThumbsWorkWithReorderedArraysAndIndependentOwners() {
        both()
        assertEquals(.5f,engine.output().steering,0f);assertEquals(1f,engine.output().throttle,0f)
        assertEquals(listOf(9,22),engine.contacts.map { it.id })
        assertEquals(listOf(Role.STEER,Role.PEDALS),engine.contacts.map { it.role })
        assertTrue(engine.contactResets.isEmpty())
    }
    @Test fun pointerDownAlsoConsumesTheAlreadyHeldThumbsLatestPosition() {
        send(TouchAction.DOWN,0,p(22,400f,200f))
        send(TouchAction.MOVE,0,p(22,400f,80f))
        send(TouchAction.POINTER_DOWN,0,p(9,100f,200f),p(22,280f,80f))
        assertEquals(1f,engine.output().brake,0f);assertEquals(0f,engine.output().throttle,0f)
        assertEquals(400f,engine.contacts.first { it.id==22 }.originX,0f)
    }
    @Test fun steeringUpConsumesCurrentPedalPositionAndPreservesItsAnchor() {
        both()
        send(TouchAction.POINTER_UP,1,p(22,280f,80f),p(9,150f,200f))
        assertEquals(Controls(brake=1f),engine.output());assertEquals(listOf(22),engine.contacts.map { it.id })
        send(TouchAction.MOVE,0,p(22,400f,80f))
        assertEquals(Controls(throttle=1f),engine.output())
        assertTrue(engine.contactResets.isEmpty())
    }
    @Test fun pedalUpConsumesCurrentSteeringPositionWithoutMovingItsAnchor() {
        send(TouchAction.DOWN,0,p(22,400f,200f))
        send(TouchAction.POINTER_DOWN,1,p(22,400f,80f),p(9,100f,200f))
        send(TouchAction.POINTER_UP,0,p(22,280f,80f),p(9,176f,200f))
        assertEquals(Controls(steering=1f),engine.output())
        send(TouchAction.MOVE,0,p(9,138f,200f))
        assertEquals(Controls(steering=.5f),engine.output())
        assertTrue(engine.contactResets.isEmpty())
    }
    @Test fun ignoredExtraFingerNeverInheritsAnOccupiedOrReleasedRole() {
        both()
        assertFalse(send(TouchAction.POINTER_DOWN,2,p(9,138f,200f),p(22,400f,80f),p(31,420f,200f)))
        send(TouchAction.POINTER_UP,1,p(9,138f,200f),p(22,400f,80f),p(31,420f,50f))
        send(TouchAction.MOVE,0,p(31,280f,0f),p(9,138f,200f))
        assertEquals(Controls(steering=.5f),engine.output());assertEquals(listOf(9),engine.contacts.map { it.id })
        assertTrue(send(TouchAction.POINTER_DOWN,1,p(9,138f,200f),p(4,400f,200f),p(31,280f,0f)))
        assertEquals(400f,engine.contacts.first { it.id==4 }.originX,0f)
    }
    @Test fun crossingPadBoundariesDoesNotReassignEitherThumb() {
        both();send(TouchAction.MOVE,0,p(22,100f,80f),p(9,400f,200f))
        assertEquals(Controls(steering=1f,brake=1f),engine.output())
        assertEquals(Role.STEER,engine.contacts.first { it.id==9 }.role)
        assertEquals(Role.PEDALS,engine.contacts.first { it.id==22 }.role)
    }
    @Test fun reusedPointerIdGetsANewAnchorOnlyAfterANewDown() {
        both();send(TouchAction.POINTER_UP,0,p(9,138f,200f),p(22,400f,80f))
        send(TouchAction.MOVE,0,p(9,800f,0f),p(22,400f,80f))
        assertEquals(0f,engine.output().steering,0f)
        send(TouchAction.POINTER_DOWN,1,p(22,400f,80f),p(9,80f,190f))
        send(TouchAction.MOVE,0,p(9,118f,190f),p(22,400f,80f))
        assertEquals(.5f,engine.output().steering,0f);assertEquals(1f,engine.output().throttle,0f)
        assertEquals(80f,engine.contacts.first { it.id==9 }.originX,0f)
    }
    @Test fun newDownClearsOrphansBeforeStartingANewAndroidStream() {
        both();send(TouchAction.DOWN,0,p(5,420f,210f))
        assertEquals(Controls(),engine.output());assertEquals(listOf(5),engine.contacts.map { it.id })
        assertEquals("Android ACTION_DOWN stream boundary",engine.contactResets.last().reason)
    }
    @Test fun staleDownStillClearsOrphansButCannotAcquireOrMoveInput() {
        both();send(TouchAction.DOWN,0,p(5,420f,210f),fresh=false)
        assertEquals(Controls(),engine.output());assertTrue(engine.contacts.isEmpty())
    }
    @Test fun finalUpEndsTheWholeStreamAndOldMovesCannotRestoreIt() {
        both();send(TouchAction.UP,0,p(22,400f,80f),fresh=false)
        assertEquals(Controls(),engine.output());assertTrue(engine.contacts.isEmpty())
        send(TouchAction.MOVE,0,p(9,138f,200f),p(22,400f,80f))
        assertEquals(Controls(),engine.output())
    }
    @Test fun stalePointerUpReleasesItsOwnerWithoutApplyingOldSurvivorPositions() {
        both();send(TouchAction.POINTER_UP,1,p(22,280f,80f),p(9,138f,200f),fresh=false)
        assertEquals(Controls(throttle=1f),engine.output())
        send(TouchAction.MOVE,0,p(22,280f,80f))
        assertEquals(Controls(brake=1f),engine.output())
    }
    @Test fun missingOrInvalidPointerReleasesOnlyItsOwnControl() {
        both();send(TouchAction.MOVE,0,p(22,400f,80f))
        assertEquals(Controls(throttle=1f),engine.output())
        send(TouchAction.POINTER_DOWN,0,p(9,100f,200f),p(22,400f,80f))
        send(TouchAction.MOVE,0,p(22,Float.NaN,80f),p(9,138f,200f))
        assertEquals(Controls(steering=.5f),engine.output());assertEquals(listOf(9),engine.contacts.map { it.id })
    }
    @Test fun cancelAndOutsideAlwaysReleaseEvenWithNoPointersAndStaleSamples() {
        for(action in listOf(TouchAction.CANCEL,TouchAction.OUTSIDE)) {
            both();send(action,0,fresh=false)
            assertEquals(Controls(),engine.output());assertTrue(engine.contacts.isEmpty())
            send(TouchAction.MOVE,0,p(22,400f,80f));assertEquals(Controls(),engine.output())
        }
    }
    @Test fun rapidSweepsAndPointerArrayReorderingNeverResetOrDelayPedals() {
        both()
        repeat(200) { i ->
            val pedal=p(22,if(i%2==0)280f else 400f,80f);val steer=p(9,138f,200f)
            val points=if(i%3==0)arrayOf(pedal,steer) else arrayOf(steer,pedal)
            send(TouchAction.MOVE,0,*points)
            assertEquals(.5f,engine.output().steering,0f)
            assertEquals(if(i%2==0)Controls(.5f,1f,0f) else Controls(.5f,0f,1f),engine.output())
        }
        assertTrue(engine.contactResets.isEmpty())
    }
    @Test fun stoppedGestureCannotBeRestoredByQueuedMovesAfterResume() {
        both();engine.setPaused(true)
        send(TouchAction.MOVE,0,p(9,138f,200f),p(22,400f,80f))
        engine.setPaused(false)
        send(TouchAction.MOVE,0,p(22,280f,80f),p(9,138f,200f))
        assertTrue(engine.contacts.isEmpty());assertEquals(Controls(),engine.output())
        send(TouchAction.DOWN,0,p(22,400f,200f));send(TouchAction.MOVE,0,p(22,400f,80f))
        assertEquals(Controls(throttle=1f),engine.output())
    }
    @Test fun staleMoveAndPointerDownCannotChangeOrAcquireHeldControls() {
        both();val before=engine.output()
        send(TouchAction.MOVE,0,p(22,280f,80f),p(9,176f,200f),fresh=false)
        assertEquals(before,engine.output())
        assertFalse(send(TouchAction.POINTER_DOWN,2,p(9,176f,200f),p(22,280f,80f),p(4,420f,200f),fresh=false))
        assertEquals(before,engine.output());assertEquals(listOf(9,22),engine.contacts.map { it.id })
    }
    @Test fun gyroRoutingRetainsIndependentPedalsAndItsThrottleNeutralInterlock() {
        val e=ControlEngine().apply { setMode(DrivingMode.GYRO);gyroReady=true }
        val router=TouchInputDispatcher(e) { x,_ -> if(x<250f) Role.BRAKE else Role.THROTTLE }
        fun frame(action: TouchAction,index: Int,vararg points: TouchPointer) {
            router.dispatch(action,index,points.toList());e.output()
        }
        frame(TouchAction.DOWN,0,p(22,400f,200f))
        frame(TouchAction.MOVE,0,p(22,400f,124f));assertEquals(1f,e.output().throttle,0f)
        frame(TouchAction.POINTER_DOWN,1,p(22,400f,124f),p(9,100f,200f))
        frame(TouchAction.MOVE,0,p(9,100f,124f),p(22,400f,124f))
        assertEquals(1f,e.output().brake,0f);assertEquals(0f,e.output().throttle,0f)
        frame(TouchAction.POINTER_UP,0,p(9,100f,124f),p(22,400f,124f))
        assertEquals(Controls(),e.output());assertTrue(e.throttleNeedsNeutral())
        frame(TouchAction.MOVE,0,p(22,400f,200f));frame(TouchAction.MOVE,0,p(22,400f,124f))
        assertEquals(1f,e.output().throttle,0f);assertEquals(listOf(22),e.contacts.map { it.id })
    }
}
