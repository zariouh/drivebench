package com.drivebench.controller

import kotlin.math.*

enum class DrivingMode { TOUCH, GYRO }
enum class Role { STEER, PEDALS, BRAKE, THROTTLE }
data class Contact(val id: Int, val role: Role, var originX: Float, var originY: Float, var x: Float, var y: Float)
data class Controls(val steering: Float = 0f, val brake: Float = 0f, val throttle: Float = 0f) { companion object { internal val NEUTRAL = Controls() } }
data class ContactReset(val sequence: Long, val reason: String, val contacts: Int)

/** Input rules independent of Android, so pointer ownership and release behavior can be verified. */
class ControlEngine {
    private companion object {
        const val PRACTICE_GENERATION = -1L
    }
    var mode = DrivingMode.TOUCH
        private set
    var paused = false
        private set
    var travel = 76f
        set(value) { field = if(value.isFinite()) value.coerceIn(40f,120f) else 76f }
    var pedalSettings = AdaptivePedalSettings()
    var gyroSteering = 0f
    var gyroReady = false
    private var gyroThrottleNeedsNeutral = false
    // At most two assigned roles in either mode. Android pointer IDs and event pointer
    // count are independent of role occupancy.
    private val active = ArrayList<Contact>(2)
    internal val contactCount get() = active.size
    internal fun contactAt(index: Int) = active[index]
    internal fun contactFor(role: Role): Contact? {
        for (i in active.indices) if (active[i].role == role) return active[i]
        return null
    }
    private fun contactIndex(id: Int): Int {
        for (i in active.indices) if (active[i].id == id) return i
        return -1
    }
    val contacts: List<Contact> get() = active.toList()
    internal val hasContacts: Boolean get() = active.isNotEmpty()
    var throttleDirection=ThrottleDirection.UP
        set(value) {
            if(field==value) return
            // Release only this gesture. The dispatcher admits contacts on real DOWN events,
            // so a MOVE from the held pointer cannot re-enter with the reversed direction.
            contactFor(Role.PEDALS)?.id?.let { up(it) }
            field=value
        }
    private var sessionGeneration = 0L
    private var resetSequence = 0L
    private val resets = ArrayDeque<ContactReset>()
    private var resetHistory: List<ContactReset> = emptyList()
    val contactResets: List<ContactReset> get() = resetHistory

    fun setMode(value: DrivingMode) { releaseAll("mode changed"); gyroSteering = 0f; gyroReady = false; mode = value }
    fun setPaused(value: Boolean) {
        if (paused == value) return
        releaseAll(if(value) "controls suspended" else "controls activated"); gyroSteering = 0f; paused = value
    }
    // A fresh-input recovery keeps the generation and existing gesture.
    fun bindSession(hasIntent: Boolean, armGeneration: Long) {
        if(!hasIntent && !paused) setPaused(true)
        if(armGeneration != sessionGeneration) releaseAll("activation generation changed")
        sessionGeneration = armGeneration
    }
    fun bindConnection(connection: LinkView) {
        if (!connection.offlinePractice) {
            val active = connection.connected &&
                (connection.phase == DrivePhase.DRIVING || connection.phase == DrivePhase.RECOVERING)
            bindSession(active, connection.armGeneration)
            if (active) {
                val steering = gyroSteering
                val restoring = paused && connection.postureGrant
                setPaused(false)
                if (restoring) gyroSteering = steering
            }
            return
        }
        if (sessionGeneration != PRACTICE_GENERATION) {
            releaseAll("entering offline practice")
            sessionGeneration = PRACTICE_GENERATION
        }
        setPaused(false)
    }
    fun releaseAll(reason: String = "explicit control reset") {
        if(active.isNotEmpty()) {
            resets.addLast(ContactReset(++resetSequence,reason,active.size))
            if(resets.size>8) resets.removeFirst()
            resetHistory = resets.toList()
        }
        active.clear(); gyroThrottleNeedsNeutral = false
    }
    /** Re-express held touches in the new panel-local frame after an inset moves the view. */
    internal fun offsetTouchFrame(dx: Float, dy: Float) {
        for (i in active.indices) {
            val contact = active[i]
            contact.originX += dx
            contact.originY += dy
            contact.x += dx
            contact.y += dy
        }
    }
    fun down(id: Int, role: Role, x: Float, y: Float): Boolean {
        if (paused || !x.isFinite() || !y.isFinite() || contactIndex(id) >= 0 || contactFor(role) != null) return false
        val valid = if (mode == DrivingMode.TOUCH) role == Role.STEER || role == Role.PEDALS
            else role == Role.BRAKE || role == Role.THROTTLE
        if (!valid) return false
        active.add(Contact(id, role, x, y, x, y))
        return true
    }
    fun move(id: Int, x: Float, y: Float) {
        val index = contactIndex(id)
        if (index >= 0) moveAt(index, x, y)
    }

    internal fun moveAt(index: Int, x: Float, y: Float): Boolean {
        if (!x.isFinite() || !y.isFinite()) { releaseAt(index); return false }
        val point = active[index]
        point.x = x; point.y = y
        return true
    }

    fun up(id: Int) {
        val index = contactIndex(id)
        if (index >= 0) releaseAt(index)
    }

    internal fun releaseAt(index: Int) {
        if (active.removeAt(index).role == Role.THROTTLE) gyroThrottleNeedsNeutral = false
    }

    private val pedalScratch = AdaptivePedalMapper.Result()
    private var lastOutput = Controls.NEUTRAL

    private fun controls(steering: Float, brake: Float = 0f, throttle: Float = 0f): Controls {
        if (lastOutput.steering.toBits() != steering.toBits() || lastOutput.brake.toBits() != brake.toBits() ||
            lastOutput.throttle.toBits() != throttle.toBits()) {
            lastOutput = if (steering.toBits() == 0 && brake.toBits() == 0 && throttle.toBits() == 0)
                Controls.NEUTRAL else Controls(steering, brake, throttle)
        }
        return lastOutput
    }
    fun output(): Controls {
        if (paused || (mode == DrivingMode.GYRO && !gyroReady)) return Controls.NEUTRAL
        val distance = travel.coerceIn(40f, 140f)
        val neutral = 12f
        fun amount(displacement: Float) = ((displacement - neutral) / (distance - neutral)).coerceIn(0f, 1f).pow(1.15f)
        if (mode == DrivingMode.TOUCH) {
            val steering = contactFor(Role.STEER)?.let { ((it.x - it.originX) / distance).coerceIn(-1f, 1f) } ?: 0f
            val pedal = contactFor(Role.PEDALS) ?: return controls(steering)
            AdaptivePedalMapper.mapInto(pedal.originX-pedal.x, pedal.originY-pedal.y, pedalSettings, throttleDirection, pedalScratch)
            return controls(steering, pedalScratch.brake, pedalScratch.throttle)
        }
        val brake = contactFor(Role.BRAKE)?.let { amount(it.originY - it.y) } ?: 0f
        val rawThrottle = contactFor(Role.THROTTLE)?.let { amount(it.originY - it.y) } ?: 0f
        if (rawThrottle <= .01f) gyroThrottleNeedsNeutral = false
        if (brake > .02f && rawThrottle > .01f) gyroThrottleNeedsNeutral = true
        val throttle = if (brake > .02f || gyroThrottleNeedsNeutral) 0f else rawThrottle
        return controls(if (gyroSteering.isFinite()) gyroSteering.coerceIn(-1f, 1f) else 0f, brake, throttle)
    }
    fun throttleNeedsNeutral(): Boolean = mode == DrivingMode.GYRO && gyroThrottleNeedsNeutral
}

data class Quaternion(val x: Double, val y: Double, val z: Double, val w: Double) {
    fun normalized(): Quaternion? {
        val length = sqrt(x*x + y*y + z*z + w*w)
        if (!length.isFinite() || length < .00001) return null
        return Quaternion(x/length, y/length, z/length, w/length)
    }
    // Device-to-world rotation. Take the screen-plane components of world up in device coordinates.
    internal fun screenUpX() = 2 * (x*z - w*y)
    internal fun screenUpY() = 2 * (y*z + w*x)

}

class RotationSample private constructor(private val x: Double, private val y: Double,
    private val z: Double, private val w: Double, val timestamp: Long) {
    constructor(rotation: Quaternion, timestamp: Long) : this(rotation.x, rotation.y, rotation.z, rotation.w, timestamp)
    val rotation get() = Quaternion(x, y, z, w)

    // Preserve the original second normalization, including its rounding, once per detached
    // sample. Held-sample filter evaluations can then reuse the same projection.
    internal val projectionValid: Boolean
    internal val projectionX: Double
    internal val projectionY: Double
    init {
        val length = sqrt(x*x + y*y + z*z + w*w)
        projectionValid = length.isFinite() && length >= .00001
        if (projectionValid) {
            val nx = x/length
            val ny = y/length
            val nz = z/length
            val nw = w/length
            projectionX = 2 * (nx*nz - nw*ny)
            projectionY = 2 * (ny*nz + nw*nx)
        } else {
            projectionX = 0.0
            projectionY = 0.0
        }
    }

    // Written by the sensor worker before the volatile mailbox store.
    internal var capture: CompactInputDiagnostics? = null
    internal var callbackUs = 0L
    internal var captureOrdinal = 0L
    internal var firstCaptureOrdinal = 0L
    internal var subscription = 0L
    companion object {
        internal fun fromSensor(values: FloatArray, timestamp: Long, previousTimestamp: Long): RotationSample? {
            if (values.size < 3 || timestamp <= previousTimestamp) return null
            val x = values[0].toDouble()
            val y = values[1].toDouble()
            val z = values[2].toDouble()
            val w = if (values.size >= 4) values[3].toDouble() else sqrt((1 - x*x - y*y - z*z).coerceAtLeast(0.0))
            val length = sqrt(x*x + y*y + z*z + w*w)
            if (!length.isFinite() || length < .00001) return null
            return RotationSample(x/length, y/length, z/length, w/length, timestamp)
        }
    }
}
internal enum class GyroCalibrationReason {
    INITIAL, CENTERED, CENTER_REJECTED, MODE_CHANGE, DISPLAY_ROTATION, CONNECTION,
    INVALID_MEASUREMENT, SENSOR_SUBSCRIPTION, FLAT_CENTER
}

internal enum class GravityReference { UNAVAILABLE, USABLE, FLAT_CENTER, FLAT_SAMPLE }

class GyroSteering {
    private companion object {
        const val SMOOTHING_SECONDS = 0.020
        const val LOSS_SQUARED = .25 * .25
        const val ACQUIRE_SQUARED = .30 * .30
    }
    var fullTurnDegrees = 30.0
        set(value) { field = if(value.isFinite()) value.coerceIn(15.0,60.0) else 30.0 }
    var inverted = false
    @Volatile var calibrated = false
        private set
    internal var measuredNeutral = false
        private set
    private var centerX = 0.0
    private var centerY = 0.0
    private var centerSquared = 0.0
    internal var gravityReference = GravityReference.UNAVAILABLE
        private set
    internal var rawGravityAngle = 0.0
        private set
    internal val referenceUsable get() = gravityReference == GravityReference.USABLE
    internal val needsUpright get() = gravityReference == GravityReference.FLAT_CENTER ||
        gravityReference == GravityReference.FLAT_SAMPLE
    private var centeredDisplayRotation: Int? = null
    private var filtered = 0.0
    private var lastFrame = 0L
    internal var calibrationGeneration = 0L
        private set
    internal var calibrationReason = GyroCalibrationReason.INITIAL
        private set

    fun reset() = reset(GyroCalibrationReason.INITIAL)

    internal fun reset(reason: GyroCalibrationReason) {
        calibrationGeneration++
        calibrationReason = reason
        centerX = 0.0
        centerY = 0.0
        centerSquared = 0.0
        gravityReference = GravityReference.UNAVAILABLE
        centeredDisplayRotation = null
        calibrated = false
        clearMotion()
    }
    fun clearMotion() {
        // The lower tracking threshold is only valid across continuous observations.
        // Preserve flat-pose explanations and the calibrated center across suspension.
        if (referenceUsable) gravityReference = GravityReference.UNAVAILABLE
        filtered = 0.0
        lastFrame = 0
        measuredNeutral = false
    }
    fun center(sample: RotationSample?, now: Long, displayRotation: Int? = null): Boolean {
        reset(GyroCalibrationReason.CENTER_REJECTED)
        if (sample == null || now - sample.timestamp !in 0..100_000_000L) return false
        if (!sample.projectionValid) return false
        val x = sample.projectionX
        val y = sample.projectionY
        val squared = x*x + y*y
        if (squared < ACQUIRE_SQUARED) {
            gravityReference = GravityReference.FLAT_CENTER
            calibrationReason = GyroCalibrationReason.FLAT_CENTER
            return false
        }
        centerX = x
        centerY = y
        centerSquared = squared
        // Even a successful Center requires a subsequent real steering evaluation.
        gravityReference = GravityReference.UNAVAILABLE
        centeredDisplayRotation = displayRotation
        calibrationReason = GyroCalibrationReason.CENTERED
        calibrated = true; return true
    }
    internal fun invalidateForDisplayRotation(rotation: Int): Boolean {
        val centered = centeredDisplayRotation ?: return false
        if (rotation == centered) return false
        reset(GyroCalibrationReason.DISPLAY_ROTATION)
        return true
    }
    fun sample(sample: RotationSample?, now: Long): Float = sample(sample, now, null)

    internal fun sample(sample: RotationSample?, now: Long, observation: GyroFilterObservation?): Float {
        observation?.begin()
        if (!calibrated) return 0f
        if (sample == null || now - sample.timestamp !in 0..100_000_000L) { reset(GyroCalibrationReason.INVALID_MEASUREMENT); return 0f }
        if (!sample.projectionValid) { reset(GyroCalibrationReason.INVALID_MEASUREMENT); return 0f }
        val x = sample.projectionX
        val y = sample.projectionY
        val squared = x*x + y*y
        gravityReference = if (squared < if (referenceUsable) LOSS_SQUARED else ACQUIRE_SQUARED)
            GravityReference.FLAT_SAMPLE else GravityReference.USABLE
        if (observation != null) {
            observation.gravityReference = gravityReference
            observation.sampleProjection = sqrt(squared)
            observation.centerProjection = sqrt(centerSquared)
        }
        if (!referenceUsable) {
            clearMotion()
            return 0f
        }
        var angle = Math.toDegrees(atan2(centerY*x - centerX*y, centerX*x + centerY*y))
        if (angle >= 180) angle -= 360
        rawGravityAngle = angle
        val direction = if (inverted) 1.0 else -1.0
        val deadZone = 1.2
        measuredNeutral = abs(angle) <= deadZone
        val normalized = (max(0.0, abs(angle)-deadZone) / (fullTurnDegrees.coerceIn(15.0, 60.0)-deadZone)).coerceIn(0.0, 1.0)
        val target = direction * sign(angle) * normalized
        val first = lastFrame == 0L
        val raw = if (first) .016 else (now-lastFrame)/1e9
        val dt = raw.coerceIn(.001, .05)
        lastFrame = now
        filtered += (target-filtered) * (1-exp(-dt / SMOOTHING_SECONDS))
        if (observation != null) {
            observation.rawDegrees = angle
            observation.target = target
            observation.output = filtered
            observation.timeStep = when {
                first -> 1
                raw < .001 -> 2
                raw > .05 -> 3
                else -> 0
            }
            observation.valid = true
        }
        return filtered.toFloat()
    }
}
