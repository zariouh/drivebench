package com.drivebench.controller

import java.io.StringWriter
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.sin
import org.junit.Assert.*
import org.junit.Test

class GyroGeometryTest {
    private val now = 1_000_000_000L

    private fun rotation(degrees: Double, x: Double, z: Double): Quaternion {
        val half = Math.toRadians(degrees) / 2
        return Quaternion(x * sin(half), 0.0, z * sin(half), cos(half))
    }
    private fun pitch(degrees: Double) = rotation(degrees, 1.0, 0.0)
    private fun roll(degrees: Double) = rotation(degrees, 0.0, 1.0)

    private operator fun Quaternion.times(q: Quaternion) = Quaternion(
        w*q.x + x*q.w + y*q.z - z*q.y,
        w*q.y - x*q.z + y*q.w + z*q.x,
        w*q.z + x*q.y - y*q.x + z*q.w,
        w*q.w - x*q.x - y*q.y - z*q.z)

    // Device axes x right, y top, z out of the screen. Heading is world +Z;
    // pitch is about the zero-steer horizontal viewing axis, then roll about device +Z.
    private fun grip(heading: Double, elevation: Double, steering: Double) =
        roll(heading) * pitch(elevation) * roll(steering)

    private fun compare(gyro: GyroSteering, q: Quaternion, at: Long = now): GyroFilterObservation =
        GyroFilterObservation().also {
            it.periodic = true
            gyro.sample(RotationSample(q, at), at, it)
            it.trackGravity()
        }

    @Test fun worldYawAndViewingAngleExposeTwistCrosstalkWhileGravityKeepsNeutral() {
        val gyro = GyroSteering()
        val center = grip(0.0, 65.0, 0.0)
        assertTrue(gyro.center(RotationSample(center, now), now))
        val headingOnly = compare(gyro, grip(60.0, 65.0, 0.0))
        assertEquals(27.42, headingOnly.rawDegrees, .05)
        assertEquals(0.0, headingOnly.gravityDegrees, .0001)
        assertFalse(gyro.measuredNeutral)
        val tiltOnly = compare(gyro, grip(0.0, 40.0, 0.0))
        assertEquals(0.0, tiltOnly.rawDegrees, .0001)
        assertEquals(0.0, tiltOnly.gravityDegrees, .0001)
        val combined = compare(gyro, grip(-75.0, 42.0, 0.0))
        assertTrue(abs(combined.rawDegrees) > 10)
        assertEquals(0.0, combined.gravityDegrees, .0001)
        val neutral = compare(gyro, center, now + 50_000_000)
        assertEquals(0.0, neutral.gravityDegrees, .0001)
        assertTrue(gyro.measuredNeutral)
    }

    @Test fun gravityMeasuresBothSteeringDirectionsAcrossGripsAndSignAndWrap() {
        for (initial in listOf(-35.0, 0.0, 30.0, 170.0)) {
            val gyro = GyroSteering()
            assertTrue(gyro.center(RotationSample(grip(12.0, 70.0, initial), now), now))
            for (delta in listOf(-28.0, 14.0, 160.0, -179.0)) {
                val q = grip(-57.0, 50.0, initial + delta)
                val opposite = Quaternion(-q.x, -q.y, -q.z, -q.w)
                assertEquals(delta, compare(gyro, q).gravityDegrees, .0001)
                assertEquals(delta, compare(gyro, opposite).gravityDegrees, .0001)
                assertEquals(delta, compare(gyro, grip(110.0, 35.0, initial + delta)).gravityDegrees, .0001)
            }
        }
    }

    @Test fun flatReferenceCannotDistinguishSteeringFromHeadingAndNeverEmitsAComparisonAngle() {
        val gyro = GyroSteering()
        val flat = grip(0.0, 0.0, 0.0)
        assertTrue(gyro.center(RotationSample(flat, now), now))
        val steering = grip(0.0, 0.0, 25.0)
        val heading = grip(25.0, 0.0, 0.0)
        assertEquals(steering, heading)
        val flatResult = compare(gyro, steering)
        assertEquals(GravityReference.FLAT_CENTER, flatResult.gravityReference)
        assertTrue(flatResult.gravityDegrees.isNaN())
        assertEquals(25.0, flatResult.rawDegrees, .0001)
        assertTrue(abs(flatResult.output) > 0.0) // Existing calibrated flat driving still works.

        assertTrue(gyro.center(RotationSample(pitch(65.0), now), now))
        val almostFlat = compare(gyro, pitch(8.0))
        assertEquals(GravityReference.FLAT_SAMPLE, almostFlat.gravityReference)
        assertTrue(almostFlat.gravityDegrees.isNaN())
        assertTrue(gyro.calibrated) // The candidate geometry never owns calibration or neutral proof.
        assertEquals(GravityReference.USABLE, compare(gyro, pitch(50.0)).gravityReference)
    }

    @Test fun compactExportSamplesPoseAndRetainsValidityTransitionsBetweenTicks() {
        val gyro = GyroSteering()
        val trace = CompactInputDiagnostics(now / 1_000)
        assertTrue(gyro.center(RotationSample(pitch(65.0), now), now))
        trace.calibration(now / 1_000, gyro)
        fun record(at: Long, q: Quaternion) {
            val sample = RotationSample(q, at)
            gyro.sample(sample, at, trace.observeFilter(at))
            trace.evaluated(sample, at, 4, armed = true)
        }
        record(now, grip(60.0, 65.0, 0.0))
        record(now + 10_000_000, grip(60.0, 65.0, 0.0))
        record(now + 20_000_000, pitch(8.0))
        record(now + 30_000_000, pitch(65.0))
        trace.stop((now + 31_000_000) / 1_000)
        val rows = StringWriter().also(trace::write).toString().lines()
        assertTrue(rows.contains("input_gyro_calibration,1000000,1,1,1"))
        val poses = rows.filter { it.startsWith("input_gyro_pose,") }.map { it.split(',') }
        assertEquals(listOf("1000000", "1020000", "1030000"), poses.map { it[1] })
        assertEquals(listOf("1", "3", "1"), poses.map { it[4] })
        assertEquals("27424", poses.first()[5])
        assertEquals("0", poses.first()[7])
        assertEquals(Long.MIN_VALUE.toString(), poses[1][7])
    }

    @Test fun actualTwistSingularityCannotProveNeutral() {
        val gyro = GyroSteering()
        val engine = ControlEngine().apply { setMode(DrivingMode.GYRO) }
        assertTrue(gyro.center(RotationSample(roll(0.0), now), now))
        assertFalse(compare(gyro, pitch(180.0)).valid)
        assertFalse(gyro.calibrated)
        assertFalse(gyro.measuredNeutral)
        engine.gyroReady = gyro.calibrated
        val view = LinkView(connected = true, epoch = 2, phase = DrivePhase.RECOVERING)
        val us = now / 1000
        val snapshot = engine.inputForSession(view, us, 0, us, true, gyroPoseNeutral = gyro.measuredNeutral)!!
        assertEquals(Controls(), snapshot.controls)
        assertEquals(ResumeBlock.GYRO_NOT_READY, snapshot.activationInputBlock(us, 2))
        assertEquals(PauseCause.GYRO_DELAY, SenderHealth.interruption(snapshot, us, us))
    }
}
