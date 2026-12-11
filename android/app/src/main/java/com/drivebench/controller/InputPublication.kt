package com.drivebench.controller

/** Applies session boundaries on the input owner and publishes only to an established session. */
internal fun ControlEngine.inputForSession(connection: LinkView, nowUs: Long, touchUs: Long,
                                            sensorUs: Long, focused: Boolean, publicationId: Long = 0,
                                            gyroPoseNeutral: Boolean = false, gyroAngle: Double = 0.0): PhoneSnapshot? {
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
        disabled, connection.epoch, contactResets, publicationId = publicationId, gyroPoseNeutral = gyroPoseNeutral, gyroAngle = gyroAngle)
}

/** Immutable, detached copies: the renderer never reads or mutates the control engine. */
data class RenderContact(val id: Int, val role: Role, val originX: Float, val originY: Float, val x: Float, val y: Float)
data class ControlRenderState(val controls: Controls = Controls(), val mode: DrivingMode = DrivingMode.TOUCH,
    val paused: Boolean = true, val ready: Boolean = false, val needsNeutral: Boolean = false,
    val contacts: List<RenderContact> = emptyList(), val width: Int = 0, val height: Int = 0,
    val throttleDirection: ThrottleDirection = ThrottleDirection.UP) {
    companion object {
        fun capture(engine: ControlEngine, ready: Boolean, width: Int, height: Int,
                    controls: Controls = engine.output()): ControlRenderState =
            ControlRenderState(controls,engine.mode,engine.paused,ready,engine.throttleNeedsNeutral(),
                engine.contacts.map { RenderContact(it.id,it.role,it.originX,it.originY,it.x,it.y) },width,height,engine.throttleDirection)
    }
}

/** MotionEvent uses uptime, whereas network/sensor freshness uses elapsed realtime. */
object InputEventTime {
    fun elapsedUs(eventUptimeMs: Long, uptimeNowMs: Long, elapsedNowUs: Long): Long? {
        val ageMs=uptimeNowMs-eventUptimeMs
        if(ageMs !in 0..50) return null
        return (elapsedNowUs-(ageMs+1)*1000).takeIf { it>0 }
    }
}

/** Single input-looper owner; at most the latest position source waits for publication. */
class InputDispatchProgress {
    private var positionUs=0L
    fun position(eventUptimeMs: Long, uptimeNowMs: Long, elapsedNowUs: Long): Boolean {
        val source=InputEventTime.elapsedUs(eventUptimeMs,uptimeNowMs,elapsedNowUs) ?: return false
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
            UdpRate.EXPERIMENT_90 -> 11
            UdpRate.EXPERIMENT_120 -> 8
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
    private var lastAcceptedTimestamp = 0L // sensor worker only
    val latest get() = if (retired) null else slot

    inline fun receive(values: FloatArray, timestamp: Long, observe: (RotationSample?) -> Unit): RotationSample? {
        if (retired) return null
        val sample = RotationSample.fromSensor(values, timestamp, lastAcceptedTimestamp)
        observe(sample)
        if (retired) return null
        if (sample != null) {
            lastAcceptedTimestamp = timestamp
            slot = sample
        } else if (timestamp > lastAcceptedTimestamp) {
            // A corrupt newer measurement invalidates the mailbox without forgetting the
            // previous accepted timestamp. A duplicate or older callback cannot replace it.
            invalidMeasurementNs = timestamp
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
