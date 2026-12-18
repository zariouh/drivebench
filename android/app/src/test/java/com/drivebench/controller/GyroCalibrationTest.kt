package com.drivebench.controller

import kotlin.math.cos
import kotlin.math.sin
import org.junit.Assert.*
import org.junit.Test

class GyroCalibrationTest {
    private val base = 1_000_000_000L
    private val period = 16_666_667L

    private fun twist(degrees: Double) = uprightGyro(degrees)
    private fun screenRoll(degrees: Double): Quaternion {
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
        assertEquals(.5, a!!.rotation.z, .001)
        assertEquals(a.rotation.w, b!!.rotation.w, .001)
        assertEquals(Quaternion(0.0, 0.0, 0.0, 1.0),
            RotationSample.fromSensor(floatArrayOf(0f, 0f, 0f, 2f), base, 0)!!.rotation)
    }

    @Test fun differentUprightGripsCanCalibrateNeutralWithNoReferenceDrift() {
        val g = GyroSteering()
        for ((i, grip) in listOf(twist(0.0), twist(180.0), twist(31.0)).withIndex()) {
            assertTrue(g.center(RotationSample(grip, base), base, i))
            assertEquals(0f, g.sample(RotationSample(grip, base), base), 0f)
            assertTrue(g.measuredNeutral)
        }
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
        assertEquals(-target * .5507f, feed(angle, 1), .001f)
        repeat(28_798) { feed(angle, it + 2) }
        val held = feed(angle, 28_800)
        assertEquals(-target, held, .000001f)
        assertTrue(feed(-angle, 28_801) > 0f)
        assertTrue(feed(-angle, 28_802) > 0f)
        repeat(12) { feed(0.0, 28_803 + it) }
        assertEquals(0f, feed(0.0, 28_815), .0001f)
        g.clearMotion()
        assertTrue(g.calibrated)
        assertEquals(0f, feed(0.0, 28_816), 0f)
    }

    @Test fun rateResponseUsesElapsedTimeAndRejectsCenterJitterAtEachRequestedPeriod() {
        for (rate in UdpRate.entries) {
            val gyro = GyroSteering()
            val periodNs = rate.gyroRequestUs(5_000) * 1000L
            assertTrue(gyro.center(RotationSample(twist(0.0), base), base))
            var at = base
            fun feed(angle: Double): Float {
                at += periodNs
                return gyro.sample(RotationSample(twist(angle), at), at)
            }
            repeat(6) {
                assertEquals(0f, feed(if (it % 2 == 0) 1.1 else -1.1), 0f)
                assertTrue(gyro.measuredNeutral)
            }
            for (step in 1..6) {
                val expected = 1 - kotlin.math.exp(-step * periodNs / 20_000_000.0)
                assertEquals(expected, -feed(30.0).toDouble(), .000001)
                assertFalse(gyro.measuredNeutral)
            }
            assertTrue(feed(0.0) < 0f)
            assertTrue(gyro.measuredNeutral)
        }
    }

    @Test fun nominalSixtyHertzStepReversalAndReturnCrossTheirExpectedSamples() {
        val gyro = GyroSteering()
        assertTrue(gyro.center(RotationSample(twist(0.0), base), base))
        gyro.sample(RotationSample(twist(0.0), base), base)
        var sample = 0L
        fun update(angle: Double): Float {
            val at = base + (++sample) * period
            return gyro.sample(RotationSample(twist(angle), at), at)
        }
        val step = List(12) { -update(30.0) }
        assertEquals(0, step.indexOfFirst { it >= .5f })
        assertEquals(2, step.indexOfFirst { it >= .9f })
        assertTrue(step.zipWithNext().all { (previous, next) -> previous <= next && next <= 1f })
        val reverse = List(12) { update(-30.0) }
        assertTrue(reverse.first() > 0f)
        assertEquals(3, reverse.indexOfFirst { it >= .9f })
        assertTrue(reverse.zipWithNext().all { (previous, next) -> previous <= next && next <= 1f })
        val firstReturn = update(0.0)
        assertTrue(gyro.measuredNeutral)
        assertTrue(firstReturn > .4f)
        assertTrue(update(0.0) > .1f)
        assertTrue(update(0.0) < .1f)
    }

    @Test fun sampledFilterPhaseAgreesWithTwentyMillisecondModel() {
        for (frequency in listOf(1, 2, 5)) {
            val gyro = GyroSteering()
            assertTrue(gyro.center(RotationSample(twist(0.0), base), base))
            var sine = 0.0
            var cosine = 0.0
            val sampleAngle = 2 * Math.PI * frequency / 60
            for (i in 1..360) {
                val phase = sampleAngle * i
                val at = base + i * period
                // The offset keeps the whole wave outside the dead zone and away from saturation.
                val signal = -gyro.sample(RotationSample(twist(14 + 4 * sin(phase)), at), at) - scale(14.0)
                if (i > 120) {
                    sine += signal * sin(phase)
                    cosine += signal * cos(phase)
                }
            }
            val observed = kotlin.math.atan2(-cosine, sine)
            val decay = kotlin.math.exp(-period / 20_000_000.0)
            val expected = kotlin.math.atan2(decay * sin(sampleAngle), 1 - decay * cos(sampleAngle))
            assertEquals(expected, observed, .00001)
        }
    }

    @Test fun syntheticSixtyMinuteGripAndTurnDoNotAccumulateCenterBias() {
        val gyro = GyroSteering()
        val grip = Quaternion(.2, .4, -.5, .8).normalized()!!
        assertTrue(gyro.center(RotationSample(grip, base), base, 1))
        val slightTurn = combine(grip, screenRoll(14.0))
        var output = 0f
        for (i in 1..216_000) {
            val at = base + i * period
            val moving = i > 108_000
            output = gyro.sample(RotationSample(if (moving) slightTurn else grip, at), at)
            if (!moving) assertEquals(0f, output, 0f)
        }
        assertEquals(-scale(14.0), output, .000001f)
        repeat(20) { i ->
            val at = base + (216_001 + i) * period
            output = gyro.sample(RotationSample(grip, at), at)
        }
        assertTrue(gyro.calibrated && gyro.measuredNeutral)
        assertEquals(0f, output, .000001f)
    }

    private fun scale(angle: Double) = ((angle - 1.2) / (30.0 - 1.2)).toFloat()

    @Test fun twentyMillisecondFilterMatchesStepReversalReturnAndIrregularDelivery() {
        val gyro = GyroSteering()
        assertTrue(gyro.center(RotationSample(twist(0.0), base), base))
        var at = base
        var before = 0.0
        var after = 0.0
        val sequence = listOf(14.0 to 16L, 14.0 to 11L, 14.0 to 23L, -14.0 to 9L,
            -14.0 to 17L, 0.0 to 23L, 0.0 to 39L, .8 to 12L, -.8 to 17L, .8 to 21L)
        for ((angle, interval) in sequence) {
            at += interval * 1_000_000
            val target = -kotlin.math.sign(angle) * scale(kotlin.math.abs(angle)).coerceAtLeast(0f)
            before += (target - before) * (1 - kotlin.math.exp(-interval / 25.0))
            after += (target - after) * (1 - kotlin.math.exp(-interval / 20.0))
            val actual = gyro.sample(RotationSample(twist(angle), at), at)
            assertEquals(after, actual.toDouble(), .000001)
        }
        assertTrue(kotlin.math.abs(after) < kotlin.math.abs(before))
        gyro.clearMotion()
        repeat(30) { i ->
            at += (10 + i % 11) * 1_000_000
            assertEquals(0f, gyro.sample(RotationSample(twist(if (i % 2 == 0) .8 else -.8), at), at), 0f)
            assertTrue(gyro.measuredNeutral)
        }
    }

    @Test fun smallFluctuationsOutsideTheDeadZoneAreStillAttenuated() {
        val gyro = GyroSteering()
        assertTrue(gyro.center(RotationSample(twist(0.0), base), base))
        var positive = 0f
        var negative = 0f
        repeat(80) { i ->
            val now = base + i * period
            val value = gyro.sample(RotationSample(twist(if (i % 2 == 0) 14.2 else 13.8), now), now)
            if (i % 2 == 0) positive = value else negative = value
        }
        val peakToPeak = kotlin.math.abs(positive - negative)
        val unfiltered = scale(14.2) - scale(13.8)
        assertEquals(.394, (peakToPeak / unfiltered).toDouble(), .002)
    }

    @Test fun suppressedOutputCannotProveNeutralDuringInitialActivationOrForegroundReturn() {
        val gyro = GyroSteering()
        assertTrue(gyro.center(RotationSample(twist(0.0), base), base))
        val engine = ControlEngine().apply { setMode(DrivingMode.GYRO) }
        val state = SessionCoordinator(PauseHistory())
        fun ack(us: Long, epoch: Long, armed: Boolean = false, recovering: Boolean = false, recoveries: Long = 0) =
            state.ack(ControlAck(armed, true, true, epoch, state.command().id, "PC", true, recovering, recoveries), us)
        var sequence = 0L
        fun plan(us: Long, angle: Double, echo: Boolean = false, sensorUs: Long = us): SendPlan {
            engine.gyroSteering = gyro.sample(RotationSample(twist(angle), sensorUs * 1000), us * 1000)
            engine.gyroReady = gyro.calibrated && gyro.referenceUsable
            val snapshot = engine.inputForSession(state.view, us, 0, sensorUs, true,
                gyroPoseNeutral = gyro.measuredNeutral)!!
            if (state.view.phase == DrivePhase.PAUSED) assertEquals(Controls(), snapshot.controls)
            val plan = state.plan(snapshot, us, state.lastFeedbackUs)!!
            assertTrue(state.sending(++sequence, plan, us))
            if (echo) state.feedback(sequence, 0, us + 1)
            return plan
        }
        state.connected(1_001_000)
        ack(1_001_100, 1)
        plan(1_060_000, 18.0, echo = true)
        plan(1_070_000, 18.0)
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        plan(1_080_000, 0.0, sensorUs = 1_029_000)
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        plan(1_090_000, 0.0, echo = true)
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        plan(1_090_500, 0.0)
        assertEquals(DrivePhase.ARM_PENDING, state.view.phase)
        ack(1_091_000, 2, armed = true)
        plan(1_100_000, 18.0)
        ack(1_110_000, 3, recovering = true)
        assertTrue(plan(1_120_000, 18.0).armed)
        ack(1_121_000, 3, armed = true, recoveries = 1)
        state.setInteractive(false, 1_130_000)
        ack(1_131_000, 4, recoveries = 1)
        gyro.clearMotion()
        state.setInteractive(true, 1_140_000)
        plan(1_150_000, 18.0, echo = true)
        plan(1_160_000, 18.0)
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        plan(1_170_000, 0.0, echo = true)
        assertEquals(DrivePhase.PAUSED, state.view.phase)
        plan(1_170_500, 0.0)
        assertEquals(DrivePhase.ARM_PENDING, state.view.phase)
    }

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

/** Upright Rx(90°) followed by device-local screen roll. */
internal fun uprightGyro(degrees: Double = 0.0): Quaternion {
    val half = Math.toRadians(degrees) / 2
    val h = kotlin.math.sqrt(.5)
    val c = kotlin.math.cos(half) * h
    val s = kotlin.math.sin(half) * h
    return Quaternion(c, -s, s, c)
}
