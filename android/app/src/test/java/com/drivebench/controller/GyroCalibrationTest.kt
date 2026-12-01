package com.drivebench.controller

import kotlin.math.cos
import kotlin.math.sin
import org.junit.Assert.*
import org.junit.Test

class GyroCalibrationTest {
    private val base = 1_000_000_000L
    private val period = 16_666_667L

    private fun twist(degrees: Double): Quaternion {
        val half = Math.toRadians(degrees) / 2
        return Quaternion(0.0, 0.0, sin(half), cos(half))
    }

    private fun combine(a: Quaternion, b: Quaternion) = Quaternion(
        a.w*b.x + a.x*b.w + a.y*b.z - a.z*b.y,
        a.w*b.y - a.x*b.z + a.y*b.w + a.z*b.x,
        a.w*b.z + a.x*b.y - a.y*b.x + a.z*b.w,
        a.w*b.w - a.x*b.x - a.y*b.y - a.z*b.z
    )

    @Test fun normalizedSamplesRejectInvalidDuplicatesAndEarlierCallbacks() {
        assertNull(RotationSample.fromSensor(floatArrayOf(0f, 0f), base, 0))
        assertNull(RotationSample.fromSensor(floatArrayOf(0f, Float.NaN, 0f), base, 0))
        assertNull(RotationSample.fromSensor(floatArrayOf(0f, 0f, 0f, 0f), base, 0))
        assertNull(RotationSample.fromSensor(floatArrayOf(0f, 0f, 0f), base, base))
        assertNull(RotationSample.fromSensor(floatArrayOf(0f, 0f, 0f, 1f), base - 1, base))
        val a = RotationSample.fromSensor(floatArrayOf(0f, 0f, .5f), base, 0)
        val b = RotationSample.fromSensor(floatArrayOf(0f, 0f, .5f, .8660254f), base, 0)
        assertEquals(60.0, a!!.rotation.screenTwistDegrees()!!, .001)
        assertEquals(a.rotation.screenTwistDegrees()!!, b!!.rotation.screenTwistDegrees()!!, .001)
        assertEquals(Quaternion(0.0, 0.0, 0.0, 1.0),
            RotationSample.fromSensor(floatArrayOf(0f, 0f, 0f, 2f), base, 0)!!.rotation)
    }

    @Test fun unchangedGripAndPureLocalCrossAxisMotionAreNeutral() {
        val g = GyroSteering()
        val grips = listOf(twist(0.0), twist(180.0), Quaternion(.2, .4, -.5, .8).normalized()!!)
        for ((i, grip) in grips.withIndex()) {
            assertTrue(g.center(RotationSample(grip, base), base, i))
            assertEquals(0f, g.sample(RotationSample(grip, base), base), 0f)
            val cross = combine(grip, Quaternion(.5, 0.0, 0.0, .8660254037844386))
            assertEquals(0f, g.sample(RotationSample(cross, base + period), base + period), 0f)
            assertTrue(g.center(RotationSample(grip, base + 2*period), base + 2*period, i))
            assertEquals(0f, g.sample(RotationSample(grip, base + 2*period), base + 2*period), 0f)
        }
    }

    @Test fun equivalentSignsAtTheExactWrapAndSingularProjection() {
        assertEquals(-180.0, Quaternion(0.0, 0.0, 1.0, 0.0).screenTwistDegrees()!!, 0.0)
        assertEquals(-180.0, Quaternion(0.0, 0.0, -1.0, 0.0).screenTwistDegrees()!!, 0.0)
        val g = GyroSteering()
        assertTrue(g.center(RotationSample(twist(0.0), base), base, 1))
        assertEquals(0f, g.sample(RotationSample(Quaternion(1.0, 0.0, 0.0, 0.0), base), base), 0f)
        assertFalse(g.calibrated)
    }

    @Test fun filterTracksReversalAndNeverDriftsItsStoredCenterOverAnEightMinuteHold() {
        val g = GyroSteering()
        assertTrue(g.center(RotationSample(twist(0.0), base), base, 1))
        val angle = 14.0
        val target = scale(angle)
        fun feed(degrees: Double, i: Int): Float {
            val at = base + i*period
            return g.sample(RotationSample(twist(degrees), at), at)
        }
        assertEquals(-target * .4727f, feed(angle, 1), .001f)
        repeat(28_798) { feed(angle, it + 2) }
        val held = feed(angle, 28_800)
        assertEquals(-target, held, .000001f)
        assertTrue(feed(-angle, 28_801) < 0f)
        assertTrue(feed(-angle, 28_802) > 0f)
        repeat(12) { feed(0.0, 28_803 + it) }
        assertEquals(0f, feed(0.0, 28_815), .0001f)
        g.clearMotion()
        assertTrue(g.calibrated)
        assertEquals(0f, feed(0.0, 28_816), 0f)
    }

    private fun scale(angle: Double) = ((angle - 1.2) / (30.0 - 1.2)).toFloat()

    @Test fun reverseLandscapeWaitsForFreshCenterBeforePublishingUsableControls() {
        val g = GyroSteering()
        val engine = ControlEngine().apply { setMode(DrivingMode.GYRO) }
        val view = LinkView(connected = true, armed = true, phase = DrivePhase.DRIVING, armGeneration = 1)
        assertTrue(g.center(RotationSample(twist(0.0), base), base, 1))
        assertFalse(g.invalidateForDisplayRotation(1))
        // A recreated cockpit shares this calibration. The reversed display must retire it.
        assertTrue(g.invalidateForDisplayRotation(3))
        val reversed = RotationSample(twist(180.0), base + period)
        engine.gyroSteering = g.sample(reversed, reversed.timestamp)
        engine.gyroReady = g.calibrated
        val snapshot = engine.inputForSession(view, reversed.timestamp/1000, 0, reversed.timestamp/1000, true)!!
        assertEquals(0f, snapshot.controls.steering, 0f)
        assertEquals(DisabledReason.GYRO_UNCALIBRATED, snapshot.disabledReason)
        assertFalse(snapshot.enabled)
        assertTrue(g.center(reversed, reversed.timestamp, 3))
        assertEquals(0f, g.sample(reversed, reversed.timestamp), 0f)
        assertFalse(g.center(reversed, reversed.timestamp + 100_000_001, 3))
        assertFalse(g.calibrated)
    }
}
