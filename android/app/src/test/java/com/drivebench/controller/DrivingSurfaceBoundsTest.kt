package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class DrivingSurfaceBoundsTest {
    @Test fun expandedBoundsAdmitNewTouchesToBothModesButKeepTheSeamInactive() {
        for (mode in DrivingMode.entries) {
            val left = if (mode == DrivingMode.TOUCH) Role.STEER else Role.BRAKE
            val right = if (mode == DrivingMode.TOUCH) Role.PEDALS else Role.THROTTLE
            fun role(x: Float, y: Float) = drivingRoleAt(mode, 740f, 264f, x, y)

            assertEquals(left, role(0f, 0f))
            assertEquals(left, role(365.99f, 263.99f))
            assertNull(role(366f, 160f))
            assertNull(role(373.99f, 160f))
            assertEquals(right, role(374f, 160f))
            assertEquals(right, role(739.99f, 263.99f))
            assertNull(role(740f, 160f))
            assertNull(role(500f, 264f))
            assertNull(role(500f, -1f))
        }
    }

    @Test fun equalDpTouchGesturesPreserveSteeringCurvesFullPedalsAndHaptics() {
        for (direction in ThrottleDirection.entries) {
            val previous = replayTouch(direction, expanded = false)
            val expanded = replayTouch(direction, expanded = true)
            assertEquals(previous, expanded)
            val (frames, pulses) = expanded
            assertTrue(frames[0].steering in 0f..1f)
            assertTrue(frames[0].throttle > 0f && frames[0].throttle < 1f)
            assertEquals(1f, frames[1].throttle, 0f)
            assertEquals(0f, frames[2].throttle, 0f)
            assertEquals(0f, frames[2].brake, 0f)
            assertEquals(1f, frames[3].brake, 0f)
            assertEquals(0f, frames[3].throttle, 0f)
            assertEquals(1f, frames.last().throttle, 0f)
            assertEquals(2, pulses)
        }
    }

    @Test fun equalDpGyroPedalGesturesPreserveBrakePriorityAndNeutralRearm() {
        val previous = replayGyro(expanded = false)
        val expanded = replayGyro(expanded = true)
        assertEquals(previous, expanded)
        assertEquals(.41f, expanded[0].steering, 0f)
        assertTrue(expanded[0].throttle > 0f && expanded[0].throttle < 1f)
        assertEquals(1f, expanded[1].throttle, 0f)
        assertEquals(1f, expanded[2].brake, 0f)
        assertEquals(0f, expanded[2].throttle, 0f)
        assertEquals(0f, expanded[3].throttle, 0f)
        assertEquals(1f, expanded.last().throttle, 0f)
    }

    @Test fun footerResizeAndCrossingTheSeamDoNotReassignHeldContacts() {
        val engine = ControlEngine()
        var height = 264f
        val input = TouchInputDispatcher(engine) { x, y ->
            drivingRoleAt(engine.mode, 740f, height, x, y)
        }
        val steer = TouchPointer(1, 354f, 234f)
        val pedal = TouchPointer(2, 392f, 234f)
        input.dispatch(TouchAction.DOWN, 0, listOf(steer))
        input.dispatch(TouchAction.POINTER_DOWN, 1, listOf(steer, pedal))
        val held = engine.contacts
        height = 218f
        input.dispatch(TouchAction.MOVE, 0, listOf(pedal.copy(x = 266f), steer.copy(x = 430f)))

        assertSame(held[0], engine.contacts[0])
        assertSame(held[1], engine.contacts[1])
        assertEquals(Role.STEER, held[0].role)
        assertEquals(Role.PEDALS, held[1].role)
        assertEquals(354f, held[0].originX, 0f)
        assertEquals(392f, held[1].originX, 0f)
        assertEquals(1f, engine.output().steering, 0f)
        assertEquals(1f, engine.output().brake, 0f)
        input.dispatch(TouchAction.CANCEL, 0, emptyList())
        assertEquals(Controls(), engine.output())
    }

    @Test fun insetTranslationKeepsPhysicalAnchorsOutputsAndHapticState() {
        val engine = ControlEngine()
        val input = TouchInputDispatcher(engine) { x, y ->
            drivingRoleAt(engine.mode, 740f, 264f, x, y)
        }
        val steer = TouchPointer(7, 100f, 155f)
        val pedal = TouchPointer(9, 520f, 155f)
        input.dispatch(TouchAction.DOWN, 0, listOf(steer))
        input.dispatch(TouchAction.POINTER_DOWN, 1, listOf(steer, pedal))
        val held = engine.contacts
        var pulses = 0
        val haptics = NeutralPedalHaptics({ pulses++ }, {})
        val turned = steer.copy(x = steer.x + 30f)
        val pressed = pedal.copy(x = pedal.x - 30f, y = pedal.y - 110f)
        input.dispatch(TouchAction.MOVE, 0, listOf(turned, pressed))
        val before = engine.output()
        assertTrue(before.throttle > 0f)
        haptics.position(engine, before, true, 100)

        engine.offsetTouchFrame(-12f, -22f)
        assertEquals(before, engine.output())
        val stationary = listOf(turned, pressed).map { it.copy(x = it.x - 12f, y = it.y - 22f) }
        input.dispatch(TouchAction.MOVE, 0, stationary)
        assertEquals(before, engine.output())
        assertSame(held[0], engine.contacts[0])
        assertSame(held[1], engine.contacts[1])
        assertEquals(steer.x, held[0].originX + 12f, 0f)
        assertEquals(pedal.y, held[1].originY + 22f, 0f)
        haptics.position(engine, engine.output(), true, 200)
        assertEquals(0, pulses)

        input.dispatch(TouchAction.MOVE, 0, listOf(stationary[0], stationary[1].copy(x = stationary[1].x - 90f)))
        assertEquals(1f, engine.output().brake, 0f)
        haptics.position(engine, engine.output(), true, 300)
        assertEquals(1, pulses)
    }

    private fun replayTouch(direction: ThrottleDirection, expanded: Boolean): Pair<List<Controls>, Int> {
        val engine = ControlEngine().apply {
            travel = 96f
            pedalSettings = AdaptivePedalSettings(146f, 44f, 1.6f)
            throttleDirection = direction
        }
        val offset = if (expanded) 18f else 0f
        val input = replayDispatcher(engine, expanded)
        val steer = TouchPointer(4, 90f + offset, 120f + offset)
        val pedal = TouchPointer(17, 480f + offset, (if (direction == ThrottleDirection.UP) 160f else 48f) + offset)
        val sign = if (direction == ThrottleDirection.UP) -1 else 1
        var pulses = 0
        val haptics = NeutralPedalHaptics({ pulses++ }, {})
        assertTrue(input.dispatch(TouchAction.DOWN, 0, listOf(steer)))
        assertTrue(input.dispatch(TouchAction.POINTER_DOWN, 1, listOf(steer, pedal)))
        val frames = listOf(0f to 74f, 0f to 146f, 44f to 146f, 146f to 146f, 44f to 146f, 0f to 146f)
            .mapIndexed { index, (inward, acceleration) ->
                input.dispatch(TouchAction.MOVE, 0, listOf(
                    pedal.copy(x = pedal.x - inward, y = pedal.y + sign * acceleration),
                    steer.copy(x = steer.x + 32f)
                ))
                engine.output().also { haptics.position(engine, it, true, (index + 1) * 100L) }
            }
        return frames to pulses
    }

    private fun replayGyro(expanded: Boolean): List<Controls> {
        val engine = ControlEngine().apply {
            setMode(DrivingMode.GYRO)
            gyroReady = true
            gyroSteering = .41f
            travel = 96f
        }
        val offset = if (expanded) 18f else 0f
        val input = replayDispatcher(engine, expanded)
        val brake = TouchPointer(4, 90f + offset, 160f + offset)
        val throttle = TouchPointer(17, 480f + offset, 160f + offset)
        assertTrue(input.dispatch(TouchAction.DOWN, 0, listOf(brake)))
        assertTrue(input.dispatch(TouchAction.POINTER_DOWN, 1, listOf(brake, throttle)))
        fun move(brakeDp: Float, throttleDp: Float): Controls {
            input.dispatch(TouchAction.MOVE, 0, listOf(
                throttle.copy(y = throttle.y - throttleDp), brake.copy(y = brake.y - brakeDp)
            ))
            return engine.output()
        }
        val partial = move(0f, 50f)
        val full = move(0f, 96f)
        val both = move(96f, 96f)
        input.dispatch(TouchAction.POINTER_UP, 0, listOf(brake.copy(y = brake.y - 96f), throttle.copy(y = throttle.y - 96f)))
        val latched = engine.output()
        move(0f, 0f)
        return listOf(partial, full, both, latched, move(0f, 96f))
    }

    private fun replayDispatcher(engine: ControlEngine, expanded: Boolean) = TouchInputDispatcher(engine) { x, y ->
        if (expanded) drivingRoleAt(engine.mode, 740f, 264f, x, y)
        else if (x in 0f..<352f && y in 0f..<218f) {
            if (engine.mode == DrivingMode.TOUCH) Role.STEER else Role.BRAKE
        } else if (x in 364f..<716f && y in 0f..<218f) {
            if (engine.mode == DrivingMode.TOUCH) Role.PEDALS else Role.THROTTLE
        } else null
    }
}
