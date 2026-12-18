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
        }

    @Test fun worldYawAndViewingAngleExposeTwistCrosstalkWhileGravityKeepsNeutral() {
        val gyro = GyroSteering()
        val center = grip(0.0, 65.0, 0.0)
        assertTrue(gyro.center(RotationSample(center, now), now))
        val headingOnly = compare(gyro, grip(60.0, 65.0, 0.0))
        // Old relative twist about the center device normal for this world-Z rotation.
        assertEquals(27.42, Math.toDegrees(2 * kotlin.math.atan(kotlin.math.tan(Math.PI / 6) *
            cos(Math.toRadians(65.0)))), .05)
        assertEquals(0.0, headingOnly.rawDegrees, .0001)
        assertEquals(0.0, headingOnly.output, 0.0)
        assertTrue(gyro.measuredNeutral)
        val tiltOnly = compare(gyro, grip(0.0, 40.0, 0.0))
        assertEquals(0.0, tiltOnly.rawDegrees, .0001)
        val combined = compare(gyro, grip(-75.0, 42.0, 0.0))
        assertEquals(0.0, combined.rawDegrees, .0001)
        val neutral = compare(gyro, center, now + 50_000_000)
        assertEquals(0.0, neutral.rawDegrees, .0001)
        assertTrue(gyro.measuredNeutral)
    }

    @Test fun gravityMeasuresBothSteeringDirectionsAcrossGripsAndSignAndWrap() {
        for (initial in listOf(-35.0, 0.0, 30.0, 170.0)) {
            val gyro = GyroSteering()
            assertTrue(gyro.center(RotationSample(grip(12.0, 70.0, initial), now), now))
            for (delta in listOf(-28.0, 14.0, 160.0, -179.0)) {
                val q = grip(-57.0, 50.0, initial + delta)
                val opposite = Quaternion(-q.x, -q.y, -q.z, -q.w)
                assertEquals(delta, compare(gyro, q).rawDegrees, .0001)
                assertEquals(delta, compare(gyro, opposite).rawDegrees, .0001)
                assertEquals(delta, compare(gyro, grip(110.0, 35.0, initial + delta)).rawDegrees, .0001)
            }
        }
    }

    @Test fun flatCalibrationIsRejectedAndReferenceLossClearsMotionWithHysteresis() {
        val gyro = GyroSteering()
        assertFalse(gyro.center(RotationSample(pitch(0.0), now), now))
        assertEquals(GravityReference.FLAT_CENTER, gyro.gravityReference)
        assertFalse(gyro.measuredNeutral)

        assertTrue(gyro.center(RotationSample(pitch(65.0), now), now))
        assertTrue(abs(compare(gyro, grip(0.0, 65.0, 20.0)).output) > 0)
        assertTrue(compare(gyro, grip(0.0, 16.0, 20.0)).valid) // Above 0.25 g, below 0.30 g.
        assertEquals(GravityReference.FLAT_SAMPLE, compare(gyro, pitch(8.0)).gravityReference)
        val generation = gyro.calibrationGeneration
        assertEquals(PauseCause.GYRO_REFERENCE_FLAT, gyro.gravityReference.lossCause())
        assertNotEquals(PauseCause.CENTER_CHANGED, gyro.gravityReference.lossCause())
        assertEquals("Gyro reference unavailable — phone too flat", gyro.gravityReference.lossCause().message)
        assertFalse(gyro.measuredNeutral)
        val stillFlat = compare(gyro, grip(0.0, 16.0, 20.0))
        assertFalse(stillFlat.valid)
        assertEquals(0.0, stillFlat.output, 0.0)
        assertTrue(gyro.calibrated)
        assertTrue(compare(gyro, grip(70.0, 20.0, 20.0)).valid)
        assertFalse(gyro.measuredNeutral)
        assertTrue(compare(gyro, grip(70.0, 20.0, 0.0)).valid)
        assertTrue(gyro.measuredNeutral)
        assertEquals(generation, gyro.calibrationGeneration)
        gyro.sample(RotationSample(Quaternion(Double.NaN, 0.0, 0.0, 1.0), now), now)
        assertEquals(PauseCause.GYRO_MEASUREMENT_INVALID, gyro.gravityReference.lossCause())
        assertEquals(GyroCalibrationReason.INVALID_MEASUREMENT, gyro.calibrationReason)
    }

    @Test fun interruptedTrackingRequiresAcquisitionStrengthWithoutMovingCenter() {
        val gyro = GyroSteering()
        assertTrue(gyro.center(RotationSample(pitch(65.0), now), now))
        val generation = gyro.calibrationGeneration
        assertTrue(compare(gyro, pitch(65.0)).valid)
        assertTrue(compare(gyro, pitch(16.0), now + 10_000_000).valid)
        gyro.clearMotion()
        assertFalse(gyro.referenceUsable)
        assertFalse(gyro.measuredNeutral)
        assertFalse(compare(gyro, pitch(16.0), now + 20_000_000).valid)
        assertFalse(gyro.measuredNeutral)
        assertTrue(compare(gyro, pitch(20.0), now + 30_000_000).valid)
        assertTrue(gyro.measuredNeutral)
        assertEquals(generation, gyro.calibrationGeneration)
        assertTrue(compare(gyro, pitch(16.0), now + 40_000_000).valid)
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
        assertEquals("0", poses.first()[5])
        assertEquals(Long.MIN_VALUE.toString(), poses.first()[7])
        assertEquals(Long.MIN_VALUE.toString(), poses[1][7])
    }

    @Test fun flatDrivingPoseCannotProveNeutral() {
        val gyro = GyroSteering()
        val engine = ControlEngine().apply { setMode(DrivingMode.GYRO) }
        assertTrue(gyro.center(RotationSample(pitch(65.0), now), now))
        assertFalse(compare(gyro, pitch(0.0)).valid)
        assertTrue(gyro.calibrated)
        assertFalse(gyro.measuredNeutral)
        engine.gyroReady = gyro.referenceUsable
        val view = LinkView(connected = true, epoch = 2, phase = DrivePhase.RECOVERING)
        val us = now / 1000
        val snapshot = engine.inputForSession(view, us, 0, us, true, gyroPoseNeutral = gyro.measuredNeutral)!!
        assertEquals(Controls(), snapshot.controls)
        assertEquals(ResumeBlock.GYRO_NOT_READY, snapshot.activationInputBlock(us, 2))
        assertEquals(PauseCause.GYRO_DELAY, SenderHealth.interruption(snapshot, us, us))
    }
}
