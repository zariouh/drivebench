package com.drivebench.controller

import android.content.Context
import android.os.SystemClock
import android.view.MotionEvent
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowSystemClock
import java.time.Duration

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w640dp-h300dp-land-mdpi")
class HandbrakeTest {
    private val context: Context = RuntimeEnvironment.getApplication()
    private val engine = ControlEngine()
    private fun now() = SystemClock.elapsedRealtimeNanos() / 1000
    private val state = drivingDigital(now())
    private var pulses = 0
    private val brake = RacingHandbrake(HandbrakeSettings(vibration = HandbrakeVibration.CONTINUOUS), { state }) { if (it != HandbrakeVibration.OFF) pulses++ }
    private val pad = ControllerView(context, engine, { true }).apply {
        layout(0, 0, 600, 250)
        handbrake = brake
        brake.update(false, true)
    }
    private fun fields() = state.plan(state.drivingSample(now()), now(), now())!!.digitalStorage
    private fun send(action: Int, vararg points: Pair<Int, Int>, age: Long = 0) {
        val props = Array(points.size) { i -> MotionEvent.PointerProperties().apply { id = 10 + i } }
        val coords = Array(points.size) { i -> MotionEvent.PointerCoords().apply {
            x = points[i].first.toFloat()
            y = points[i].second.toFloat()
        } }
        val at = SystemClock.uptimeMillis() - age
        val event = MotionEvent.obtain(at, at, action, points.size, props, coords,
            0, 0, 1f, 1f, 0, 0, android.view.InputDevice.SOURCE_TOUCHSCREEN, 0)
        try { pad.onTouchEvent(event) } finally { event.recycle() }
    }

    @Test fun slideKeepsSteeringAndThrottleWithoutPulsingShortHolds() {
        send(MotionEvent.ACTION_DOWN, 100 to 100)
        send(MotionEvent.ACTION_POINTER_DOWN or 256, 100 to 100, 500 to 235)
        val origin = engine.contactFor(Role.STEER)
        for ((y, held) in listOf(201 to false, 202 to true, 197 to true, 195 to false, 203 to true)) {
            send(MotionEvent.ACTION_MOVE, (y - 65) to y, 500 to 130)
            assertSame(origin, engine.contactFor(Role.STEER))
            assertEquals((y - 165) / 76f, engine.output().steering, .001f)
            assertTrue(engine.output().throttle > 0f)
            assertEquals(0f, engine.output().brake)
            assertEquals(if (held) XboxKey.A.bit else 0, fields().held)
        }
        assertEquals(2, pulses)
        send(MotionEvent.ACTION_POINTER_UP, 138 to 203, 500 to 130)
        assertEquals(0, fields().held)
        assertTrue(fields().tapsUs.all { it == 0L })
        assertTrue(engine.output().throttle > 0f)
    }

    @Test fun independentContactsShareOneTicketAndCancelCleanly() {
        send(MotionEvent.ACTION_DOWN, 50 to 220)
        assertFalse(engine.hasContacts)
        assertEquals(Controls.NEUTRAL, engine.output())
        send(MotionEvent.ACTION_POINTER_DOWN or 256, 50 to 220, 120 to 100)
        send(MotionEvent.ACTION_MOVE, 50 to 230, 140 to 217)
        send(MotionEvent.ACTION_POINTER_UP or 256, 50 to 230, 140 to 217)
        assertEquals(1, pulses)
        assertEquals(XboxKey.A.bit, fields().held)
        send(MotionEvent.ACTION_CANCEL, 50 to 230)
        assertEquals(0, fields().held)
        assertTrue(fields().tapsUs.all { it == 0L })
        send(MotionEvent.ACTION_DOWN, 100 to 198)
        assertFalse(engine.hasContacts)
        assertFalse(brake.held)
    }

    @Test fun gyroSpansBothPadsAndIgnoresSlidingPedals() {
        engine.setMode(DrivingMode.GYRO)
        engine.gyroReady = true
        engine.gyroSteering = .4f
        send(MotionEvent.ACTION_DOWN, 100 to 155)
        send(MotionEvent.ACTION_POINTER_DOWN or 256, 100 to 220, 480 to 180)
        send(MotionEvent.ACTION_MOVE, 100 to 220, 480 to 240)
        assertFalse(brake.held)
        send(MotionEvent.ACTION_POINTER_DOWN or 512, 100 to 220, 480 to 80, 599 to 230)
        assertTrue(brake.held)
        assertTrue(engine.output().throttle > 0f)
        assertEquals(.4f, engine.output().steering)
        send(MotionEvent.ACTION_CANCEL, 100 to 220, 480 to 80, 599 to 230)
        pad.bottomObstruction = 48
        for (x in listOf(0, 300, 599)) {
            send(MotionEvent.ACTION_DOWN, x to 155)
            assertTrue(brake.held)
            assertFalse(engine.hasContacts)
            send(MotionEvent.ACTION_UP, x to 155)
            assertFalse(brake.held)
        }
        assertEquals(4, pulses)
    }

    @Test fun expiryRetiresSlideAndNewDownIsRequired() {
        send(MotionEvent.ACTION_DOWN, 120 to 100)
        send(MotionEvent.ACTION_MOVE, 120 to 220)
        assertTrue(brake.held)
        ShadowSystemClock.advanceBy(Duration.ofMillis(51))
        state.publishDigital(state.drivingSample(now()))
        brake.update(false, true)
        assertFalse(brake.held)
        ShadowSystemClock.advanceBy(Duration.ofMillis(3))
        send(MotionEvent.ACTION_MOVE, 120 to 100)
        send(MotionEvent.ACTION_MOVE, 120 to 220)
        assertEquals(0, fields().held)
        send(MotionEvent.ACTION_DOWN, 125 to 230, age = 45)
        assertFalse(brake.held)
        send(MotionEvent.ACTION_DOWN, 125 to 230)
        assertTrue(brake.held)
        state.withdrawForModal(now())
        pad.clearInteractiveInput()
        assertFalse(brake.held)
        send(MotionEvent.ACTION_MOVE, 125 to 230)
        assertFalse(brake.held)
    }

    @Test fun batchedThresholdsAndMovingInsets() {
        fun batch(y: Float) {
            val at = SystemClock.uptimeMillis()
            val event = MotionEvent.obtain(at - 2, at - 2, MotionEvent.ACTION_MOVE, 120f, y, 0)
            event.addBatch(at, 130f, 199f, 1f, 1f, 0)
            try { pad.onTouchEvent(event) } finally { event.recycle() }
        }
        // The single-pointer MotionEvent factory assigns ID zero.
        val at = SystemClock.uptimeMillis()
        val down = MotionEvent.obtain(at, at, MotionEvent.ACTION_DOWN, 100f, 100f, 0)
        try { pad.onTouchEvent(down) } finally { down.recycle() }
        batch(210f)
        assertTrue(brake.held)
        batch(185f)
        assertFalse(brake.held)
        pad.bottomObstruction = 48
        batch(210f)
        assertFalse(brake.held)
        assertEquals(30f / 76, engine.output().steering, .001f)
        assertEquals(1, pulses)
    }

    @Test fun renewedHeartbeatCannotBorrowOldSteeringAndMappedHoldHasNoTap() {
        send(MotionEvent.ACTION_DOWN, 120 to 100)
        ShadowSystemClock.advanceBy(Duration.ofMillis(51))
        state.publishDigital(state.drivingSample(now()))
        ShadowSystemClock.advanceBy(Duration.ofMillis(3))
        send(MotionEvent.ACTION_MOVE, 120 to 230)
        assertFalse(brake.held)
        val mapped = RacingHandbrake(HandbrakeSettings(key = XboxKey.X, vibration = HandbrakeVibration.OFF), { state }) { if (it != HandbrakeVibration.OFF) pulses++ }
        pad.handbrake = mapped
        mapped.update(false, true)
        send(MotionEvent.ACTION_DOWN, 120 to 230)
        assertEquals(XboxKey.X.bit, fields().held)
        val plan = state.plan(state.drivingSample(now()), now(), now())!!
        send(MotionEvent.ACTION_UP, 120 to 230)
        assertFalse(state.sending(2, plan, now(), now()))
        assertTrue(plan.reencode)
        assertEquals(0, plan.digitalStorage.held)
        assertTrue(fields().tapsUs.all { it == 0L })
        assertEquals(0, pulses)
    }

    @Test fun offlineSuspensionClearsFeedbackWithoutWaitingForAnotherTouch() {
        val frame = ControllerView::class.java.getDeclaredField("renderState").apply { isAccessible = true }
        brake.update(true, true)
        send(MotionEvent.ACTION_DOWN, 120 to 230)
        assertTrue((frame.get(pad) as ControlRenderState).handbrakeHeld)
        assertEquals(0, fields().held)
        pad.clearInteractiveInput()
        assertFalse((frame.get(pad) as ControlRenderState).handbrakeHeld)
        send(MotionEvent.ACTION_POINTER_DOWN or 256, 120 to 230, 150 to 215)
        assertFalse(brake.held)
    }

    @Test fun fixedMotorStrengthsAndCancellation() = exerciseMotor(false)
    @Test fun adjustableMotorStrengthsAndCancellation() = exerciseMotor(true)

    private fun exerciseMotor(adjustable: Boolean) {
        val motor = context.getSystemService(android.os.VibratorManager::class.java).defaultVibrator
        val shadow = org.robolectric.Shadows.shadowOf(motor)
        shadow.setHasVibrator(true)
        shadow.setHasAmplitudeControl(adjustable)
        android.provider.Settings.System.putInt(context.contentResolver, "haptic_feedback_enabled", 0)
        val worker = AndroidNeutralHaptics(context, NeutralHapticSettings(enabled = false))
        worker.start()
        try {
            ControllerView::class.java.getDeclaredField("neutralHaptics").apply {
                isAccessible = true
                set(pad, worker)
            }
            val handler = AndroidNeutralHaptics::class.java.getDeclaredField("handler").apply {
                isAccessible = true
            }.get(worker) as android.os.Handler
            fun drain() {
                val done = java.util.concurrent.CountDownLatch(1)
                handler.post { done.countDown() }
                assertTrue(done.await(2, java.util.concurrent.TimeUnit.SECONDS))
            }
            drain()
            pad.handbrake = RacingHandbrake(HandbrakeSettings(vibration = HandbrakeVibration.CONTINUOUS), { state }, pad::setHandbrakeVibration)
            pad.handbrake!!.update(true, true)
            send(MotionEvent.ACTION_DOWN, 120 to 230)
            worker.invalidate() // independent pedal reset
            drain()
            assertTrue(worker.status, shadow.isVibrating)
            assertEquals(-1, shadow.repeat)
            assertTrue(shadow.milliseconds <= 96L)
            repeat(5) {
                worker.confirmHandbrake()
                ShadowSystemClock.advanceBy(Duration.ofMillis(96))
                drain()
                assertTrue(shadow.isVibrating)
            }
            send(MotionEvent.ACTION_UP, 120 to 230)
            drain()
            assertFalse(shadow.isVibrating)
            send(MotionEvent.ACTION_DOWN, 120 to 230)
            drain()
            assertTrue(shadow.isVibrating)
            ShadowSystemClock.advanceBy(Duration.ofMillis(310))
            drain()
            assertFalse(shadow.isVibrating)
            send(MotionEvent.ACTION_UP, 120 to 230)

            // Pedal output owns the motor for its configured duration only.
            worker.configure(NeutralHapticSettings(durationMs = 25))
            drain()
            send(MotionEvent.ACTION_DOWN, 120 to 230)
            drain()
            worker.request()
            drain()
            assertEquals(25L, shadow.milliseconds)
            ShadowSystemClock.advanceBy(Duration.ofMillis(25))
            drain()
            assertTrue(shadow.isVibrating)
            assertTrue(shadow.milliseconds > 25)
            worker.request()
            drain()
            send(MotionEvent.ACTION_CANCEL, 120 to 230)
            drain()
            assertTrue(shadow.isVibrating)
            ShadowSystemClock.advanceBy(Duration.ofMillis(100))
            org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
            drain()
            assertFalse(shadow.isVibrating)

            val current = AndroidNeutralHaptics::class.java.getDeclaredField("handbrakeEffect").apply { isAccessible = true }
            for (level in HandbrakeStrength.entries) {
                worker.requestHandbrake(HandbrakeVibration.SINGLE, level)
                drain()
                if (adjustable) assertEquals(android.os.VibrationEffect.createOneShot(15L, level.pulseAmplitude), current.get(worker))
                else assertEquals(level.fixedPulseMs, shadow.milliseconds)
                worker.requestHandbrake(HandbrakeVibration.CONTINUOUS, level, preview = true)
                drain()
                assertEquals(-1, shadow.repeat)
                if (adjustable) assertEquals(android.os.VibrationEffect.createOneShot(96L, level.holdAmplitude), current.get(worker))
                else assertEquals(72L + level.fixedOnMs, shadow.milliseconds)
                ShadowSystemClock.advanceBy(Duration.ofMillis(110))
                org.robolectric.Shadows.shadowOf(android.os.Looper.getMainLooper()).idle()
                drain()
                assertFalse(shadow.isVibrating)
            }
        } finally {
            worker.close()
        }
    }

    @Test fun singleFiresOncePerEngagementAcrossGapAndDirectPress() {
        val requests = mutableListOf<HandbrakeVibration>()
        pad.handbrake = RacingHandbrake(HandbrakeSettings(), { state }) { requests.add(it) }
        pad.handbrake!!.update(true, true)
        send(MotionEvent.ACTION_DOWN, 120 to 100)
        for (y in listOf(210, 199, 205, 198, 175, 205)) send(MotionEvent.ACTION_MOVE, 120 to y)
        send(MotionEvent.ACTION_UP, 120 to 230)
        engine.setMode(DrivingMode.GYRO)
        send(MotionEvent.ACTION_DOWN, 550 to 225)
        send(MotionEvent.ACTION_CANCEL, 550 to 225)
        assertEquals(List(3) { HandbrakeVibration.SINGLE }, requests)
    }

    @Test fun preferencesAndDisabledGeometry() {
        val prefs = context.getSharedPreferences("racing", Context.MODE_PRIVATE)
        assertEquals(HandbrakeSettings(true, XboxKey.A, HandbrakeVibration.SINGLE), HandbrakeSettings.load(prefs))
        for (enabled in listOf(true, false)) {
            prefs.edit().putBoolean("handbrake_vibration", enabled).apply()
            assertEquals(if (enabled) HandbrakeVibration.CONTINUOUS else HandbrakeVibration.OFF,
                HandbrakeSettings.load(prefs).vibration)
        }
        for (mode in HandbrakeVibration.entries) {
            HandbrakeSettings(vibration = mode).save(prefs)
            assertEquals(mode, HandbrakeSettings.load(prefs).vibration)
        }
        val value = HandbrakeSettings(false, XboxKey.RB, HandbrakeVibration.OFF)
        value.save(prefs)
        assertEquals(value, HandbrakeSettings.load(prefs))
        pad.handbrake = null
        send(MotionEvent.ACTION_DOWN, 125 to 230)
        assertNotNull(engine.contactFor(Role.STEER))
        assertEquals(0, fields().held)
    }
}
