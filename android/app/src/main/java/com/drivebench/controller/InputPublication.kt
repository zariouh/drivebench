package com.drivebench.controller

/** Applies session boundaries on the input owner and publishes only to an established session. */
internal fun ControlEngine.inputForSession(connection: LinkView, nowUs: Long, touchUs: Long,
                                            sensorUs: Long, focused: Boolean,
                                            gyroPoseNeutral: Boolean = false, gyroAngle: Double = 0.0, publicationId: Long = 0): PhoneSnapshot? {
    bindConnection(connection)
    if (!connection.connected) return null

    val gyro = mode == DrivingMode.GYRO
    val disabled = when {
        !focused -> DisabledReason.WINDOW_FOCUS
        paused -> DisabledReason.ENGINE_PAUSED
        gyro && !gyroReady -> DisabledReason.GYRO_UNCALIBRATED
        else -> DisabledReason.NONE
    }
    return PhoneSnapshot(output(), nowUs, if (gyro) sensorUs else touchUs, sensorUs,
        gyro, disabled == DisabledReason.NONE, connection.armGeneration, gyroReady,
        disabled, connection.epoch, contactResets, gyroPoseNeutral = gyroPoseNeutral, gyroAngle = gyroAngle,
        movementAuthority = connection.movementAuthority, publicationId = publicationId)
}

/** Immutable, detached copies: the renderer never reads or mutates the control engine. */
data class RenderContact(val id: Int, val role: Role, val originX: Float, val originY: Float, val x: Float, val y: Float)
// Two-thumb snapshots need no ArrayList backing array. Both contacts stay detached.
private class TwoContacts(private val first: RenderContact, private val second: RenderContact) :
    AbstractList<RenderContact>(), RandomAccess {
    override val size get() = 2
    override fun get(index: Int) = when (index) {
        0 -> first
        1 -> second
        else -> throw IndexOutOfBoundsException()
    }
}

data class ControlRenderState(val controls: Controls = Controls.NEUTRAL, val mode: DrivingMode = DrivingMode.TOUCH,
    val paused: Boolean = true, val ready: Boolean = false, val needsNeutral: Boolean = false,
    val contacts: List<RenderContact> = emptyList(), val width: Int = 0, val height: Int = 0,
    val throttleDirection: ThrottleDirection = ThrottleDirection.UP,
    val handbrakeSpace: Float = 0f, val handbrakeHeld: Boolean = false) {
    companion object {
        fun capture(engine: ControlEngine, ready: Boolean, width: Int, height: Int,
                    controls: Controls = engine.output(), previous: ControlRenderState? = null,
                    handbrakeSpace: Float = 0f, handbrakeHeld: Boolean = false): ControlRenderState {
            val count = engine.contactCount
            val priorContacts = previous?.contacts
            var sameContacts = priorContacts != null && priorContacts.size == count
            if (sameContacts) {
                for (i in 0 until count) {
                    if (!priorContacts!![i].matches(engine.contactAt(i))) {
                        sameContacts = false
                        break
                    }
                }
            }
            val needsNeutral = engine.throttleNeedsNeutral()
            if (sameContacts && previous != null && previous.controls == controls && previous.mode == engine.mode &&
                previous.paused == engine.paused && previous.ready == ready && previous.needsNeutral == needsNeutral &&
                previous.handbrakeSpace == handbrakeSpace && previous.handbrakeHeld == handbrakeHeld &&
                previous.width == width && previous.height == height && previous.throttleDirection == engine.throttleDirection)
                return previous
            val contacts = when {
                count == 0 -> emptyList()
                sameContacts -> priorContacts!!
                count == 1 -> listOf(detach(engine.contactAt(0), priorContacts?.firstOrNull()))
                count == 2 -> TwoContacts(detach(engine.contactAt(0), priorContacts?.getOrNull(0)),
                    detach(engine.contactAt(1), priorContacts?.getOrNull(1)))
                else -> List(count) { i -> detach(engine.contactAt(i), priorContacts?.getOrNull(i)) }
            }
            return ControlRenderState(controls, engine.mode, engine.paused, ready, needsNeutral,
                contacts, width, height, engine.throttleDirection, handbrakeSpace, handbrakeHeld)
        }

        private fun detach(point: Contact, prior: RenderContact?) =
            if (prior != null && prior.matches(point)) prior
            else RenderContact(point.id, point.role, point.originX, point.originY, point.x, point.y)

        private fun RenderContact.matches(point: Contact): Boolean =
            id == point.id && role == point.role && originX.toBits() == point.originX.toBits() &&
                originY.toBits() == point.originY.toBits() && x.toBits() == point.x.toBits() && y.toBits() == point.y.toBits()
    }
}

/** MotionEvent uses uptime, whereas network/sensor freshness uses elapsed realtime. */
object InputEventTime {
    fun elapsedUs(eventUptimeMs: Long, uptimeNowMs: Long, elapsedNowUs: Long): Long? =
        positiveElapsedUs(eventUptimeMs, uptimeNowMs, elapsedNowUs).takeIf { it > 0 }

    internal fun positiveElapsedUs(eventUptimeMs: Long, uptimeNowMs: Long, elapsedNowUs: Long): Long {
        val ageMs = uptimeNowMs - eventUptimeMs
        if (ageMs !in 0..50) return 0
        return (elapsedNowUs - (ageMs + 1) * 1000).coerceAtLeast(0)
    }
}

/** Single input-looper owner; at most the latest position source waits for publication. */
class InputDispatchProgress {
    private var positionUs=0L
    fun position(eventUptimeMs: Long, uptimeNowMs: Long, elapsedNowUs: Long): Boolean {
        val source = InputEventTime.positiveElapsedUs(eventUptimeMs, uptimeNowMs, elapsedNowUs)
        if (source == 0L) return false
        positionUs=source;return true
    }
    fun reset() { positionUs = 0 }
    fun sourceForPublication(nowUs: Long): Long {
        val source=if(positionUs>0) minOf(positionUs,nowUs) else nowUs
        positionUs=0
        return source
    }
}

/** Main-looper fallback. Active input already provides real progress between timer callbacks. */
internal class InputPublicationCadence {
    var intervalMs = 16L
        private set
    private var lastProgressMs = -1L

    fun useRate(rate: UdpRate) {
        intervalMs = when (rate) {
            UdpRate.BASELINE -> 16
            UdpRate.EXPERIMENT_120 -> 8
            UdpRate.EXPERIMENT_240 -> 4
            UdpRate.EXPERIMENT_500 -> 2
        }
    }

    fun published(uptimeMs: Long) { lastProgressMs = uptimeMs }
    fun fallbackDelayMs(uptimeMs: Long): Long =
        if (lastProgressMs < 0) 0 else (lastProgressMs + intervalMs - uptimeMs).coerceAtLeast(0)
    fun reset() { lastProgressMs = -1 }
}

internal const val GYRO_HELD_EVALUATION_MS = 16L

internal fun gyroEvaluationDue(sample: RotationSample, previous: RotationSample?, nowNs: Long, previousNs: Long) =
    sample !== previous || nowNs - previousNs >= GYRO_HELD_EVALUATION_MS * 1_000_000


/** One mailbox per sensor registration. A retired listener can never deliver live samples. */
internal class GyroSampleMailbox {
    @Volatile private var slot: RotationSample? = null
    @Volatile var retired = false
        private set
    @Volatile var invalidMeasurementNs = 0L
        private set
    private var lastMeasurementNs = 0L // sensor worker only
    val latest get() = if (retired) null else slot

    inline fun receive(values: FloatArray, timestamp: Long, callbackNs: Long = timestamp,
                       observe: (RotationSample?) -> Unit): RotationSample? {
        if (retired) return null
        val sample = if (timestamp > callbackNs) null
            else RotationSample.fromSensor(values, timestamp, lastMeasurementNs)
        observe(sample)
        if (retired) return null
        if (sample != null) {
            lastMeasurementNs = timestamp
            slot = sample
        } else if (timestamp > lastMeasurementNs) {
            // Older positions cannot restore a pose lost to a malformed reading.
            // A future timestamp must neither become a sample nor block later real data.
            lastMeasurementNs = maxOf(lastMeasurementNs, minOf(timestamp, callbackNs))
            invalidMeasurementNs = lastMeasurementNs
            slot = null
        }
        return sample
    }

    fun clear() { slot = null }

    fun retire() {
        retired = true
        clear()
    }
}
