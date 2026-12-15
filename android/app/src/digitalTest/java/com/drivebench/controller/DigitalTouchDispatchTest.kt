package com.drivebench.controller

import android.os.SystemClock
import android.view.MotionEvent
import android.view.View
import android.widget.FrameLayout
import android.content.Context
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(manifest = Config.NONE, sdk = [34], qualifiers = "mdpi")
class DigitalTouchDispatchTest {
    @Test fun splitStreamKeepsTwoDrivingPointersAndIndependentButtonOwners() {
        val context: Context = RuntimeEnvironment.getApplication()
        val root = FrameLayout(context).apply { isMotionEventSplittingEnabled = true }
        val engine = ControlEngine()
        val pad = ControllerView(context, engine, { true })
        val horn = View(context)
        val tap = View(context)
        root.addView(pad)
        root.addView(horn)
        root.addView(tap)
        root.layout(0, 0, 600, 400)
        pad.layout(0, 0, 600, 300)
        horn.layout(0, 300, 300, 400)
        tap.layout(300, 300, 600, 400)
        val t = SystemClock.elapsedRealtimeNanos() / 1000
        val state = drivingDigital(t)
        DigitalTouchTarget(XboxKey.LB, DigitalGesture.HOLD) { state }.bind(horn)
        DigitalTouchTarget(XboxKey.A, DigitalGesture.TAP) { state }.bind(tap)
        fun fields() = state.plan(state.drivingSample(t), t, t)!!.digitalStorage
        val start = SystemClock.uptimeMillis()
        fun send(action: Int, vararg ids: Int) {
            val properties = Array(ids.size) { MotionEvent.PointerProperties().apply {
                id = ids[it]
                toolType = MotionEvent.TOOL_TYPE_FINGER
            } }
            val coords = Array(ids.size) { MotionEvent.PointerCoords().apply {
                x = if (ids[it] % 2 == 0) 450f else 100f
                y = if (ids[it] > 2) 350f else 150f
            } }
            val event = MotionEvent.obtain(start, start, action, ids.size, properties, coords,
                0, 0, 1f, 1f, 0, 0, android.view.InputDevice.SOURCE_TOUCHSCREEN, 0)
            try { assertTrue(root.dispatchTouchEvent(event)) } finally { event.recycle() }
        }
        send(MotionEvent.ACTION_DOWN, 1)
        send(MotionEvent.ACTION_POINTER_DOWN or (1 shl 8), 1, 2)
        send(MotionEvent.ACTION_POINTER_DOWN or (2 shl 8), 1, 2, 3)
        send(MotionEvent.ACTION_POINTER_DOWN or (3 shl 8), 1, 2, 3, 4)
        assertTrue("horn=${horn.isPressed} tap=${tap.isPressed} held=${fields().held} t=$t start=$start contacts=${engine.contacts}", horn.isPressed && tap.isPressed)
        send(MotionEvent.ACTION_POINTER_UP or (3 shl 8), 1, 2, 3, 4)
        assertEquals(256, fields().held)
        assertTrue(fields().tapsUs[10] > 0)
        send(MotionEvent.ACTION_POINTER_UP or (2 shl 8), 1, 2, 3)
        assertEquals(0, fields().held)
        assertEquals(listOf(1, 2), engine.contacts.map { it.id })
        assertFalse(horn.isPressed || tap.isPressed)
        send(MotionEvent.ACTION_CANCEL, 1, 2)
        assertFalse(engine.hasContacts)
    }
}
