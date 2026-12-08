package com.drivebench.controller

import java.io.Writer
import kotlin.math.abs
import kotlin.math.roundToLong

internal enum class PublicationSource { FALLBACK, TOUCH, GYRO, SETTINGS }
internal enum class InputBoundary { MODE, INTERACTIVE, ACTIVITY, OVERLAY, CALIBRATION, SENSOR, SENSOR_RATE, FALLBACK_RATE }

/** Reused by the main looper for one filter step. */
internal class GyroFilterObservation {
    var valid = false
    var target = 0.0
    var output = 0.0
    var timeStep = 0 // 0 normal, 1 first, 2 lower clamp, 3 upper clamp
    var periodic = false
    var rawDegrees = 0.0
    var referenceRotation: Quaternion? = null
    var sampleRotation: Quaternion? = null
    var gravityDegrees = Double.NaN
    var centerProjection = 0.0
    var sampleProjection = 0.0
    var gravityReference = GravityReference.UNAVAILABLE
    var previousReference = GravityReference.UNAVAILABLE

    fun begin() {
        valid = false
        referenceRotation = null
        sampleRotation = null
        gravityReference = GravityReference.UNAVAILABLE
        gravityDegrees = Double.NaN
        centerProjection = 0.0
        sampleProjection = 0.0
    }

    fun trackGravity() {
        val reference = referenceRotation ?: return
        val sample = sampleRotation ?: return
        // Both angles become ill-conditioned below 0.25 g in the screen plane.
        val minimumSquared = .25 * .25
        val x0 = reference.screenUpX()
        val y0 = reference.screenUpY()
        val x = sample.screenUpX()
        val y = sample.screenUpY()
        val centerSquared = x0*x0 + y0*y0
        val sampleSquared = x*x + y*y
        gravityReference = when {
            centerSquared < minimumSquared -> GravityReference.FLAT_CENTER
            sampleSquared < minimumSquared -> GravityReference.FLAT_SAMPLE
            else -> GravityReference.USABLE
        }
        // Transitions are retained even between periodic angle observations.
        if (!periodic && gravityReference == previousReference) return
        centerProjection = kotlin.math.sqrt(centerSquared)
        sampleProjection = kotlin.math.sqrt(sampleSquared)
        if (gravityReference != GravityReference.USABLE) return
        var angle = Math.toDegrees(kotlin.math.atan2(y0*x - x0*y, x0*x + y0*y))
        if (angle >= 180) angle -= 360
        gravityDegrees = angle
    }
}

/** Compact capture extension. Each hot-path lane has its own producer and private export lock. */
internal class CompactInputDiagnostics(private val startedUs: Long) {
    private class Summary(private val lane: String, vararg names: String) {
        val metrics = names.map { CompactAndroidTrace.Metric(it) }
        fun write(out: Writer) {
            metrics.forEach { it.writeInput(out, lane) }
        }
    }

    private class Tail(private val kind: String, private val width: Int, private val capacity: Int) {
        private val rows = LongArray(width * capacity)
        var written = 0L
            private set
        fun next(): Int = ((written++ % capacity) * width).toInt()
        operator fun set(row: Int, column: Int, value: Long) { rows[row + column] = value }
        fun write(out: Writer) {
            val overwritten = (written - capacity).coerceAtLeast(0)
            out.appendLine("input_tail_coverage,$kind,$written,$overwritten")
            for (id in overwritten until written) {
                val row = (id % capacity).toInt() * width
                out.append("input_").append(kind)
                for (column in 0 until width) out.append(',').append(rows[row + column].toString())
                out.append('\n')
            }
        }
    }

    private val motion = Summary("sensor", "measurement-gap", "valid-callback-gap", "measurement-to-callback", "all-callback-gap")
    private val armedMotion = Summary("sensor/armed-state", "measurement-gap", "valid-callback-gap", "measurement-to-callback")
    private var lastArmedMeasurementNs = 0L
    private var lastArmedCallbackUs = 0L
    private var armedDistinct = 0L
    private var subscription = 0L
    private var firstOrdinal = 0L
    private var expiredCallbacks = 0L
    private var motionPreviousNs = 0L
    private var motionPreviousCallback = 0L
    private var allPreviousCallback = 0L
    private var sensorFirstUs = 0L
    private var sensorLastUs = 0L
    private var sensorCallbacks = 0L
    private var accepted = 0L
    private var distinct = 0L
    private var invalid = 0L
    private var duplicates = 0L
    private var outOfOrder = 0L
    private var continuityBreaks = 0L
    @Volatile private var sensorCallbackUs = 0L
    @Volatile private var lastValidSensorUs = 0L

    private val main = Summary("main", "callback-to-consume", "measurement-to-consume", "gyro-calculation",
        "filter-gap", "filter-error-ppm", "publication-gap", "measurement-to-publication", "fallback-gap", "fallback-late")
    private val touch = Summary("touch", "event-age", "dispatch-to-publication-decision")
    private var touchEvents = 0L
    private var staleTouchEvents = 0L
    private var touchPublicationRequests = 0L
    @Volatile private var touchAtUs = 0L
    @Volatile private var touchAgeUs = 0L
    private val publications = PublicationSource.entries.map { Summary(it.name, "publication-execution") }
    private val attempts = LongArray(publications.size)
    private val successes = LongArray(publications.size)
    private val referenced = LongArray(3) // new, repeated, missing or regressed
    private val filterSteps = LongArray(4)
    val filter = GyroFilterObservation()
    private var nextGyroObservationNs = 0L
    private var gyroGeneration = -1L
    private val calibration = Tail("gyro_calibration", 4, 32)
    private val gyroPose = Tail("gyro_pose", 10, 960)

    // Main-looper only. Expensive comparison angles are sampled at 1 Hz or on validity transitions.
    fun observeFilter(atNs: Long): GyroFilterObservation = filter.apply { periodic = atNs >= nextGyroObservationNs }

    fun calibration(at: Long, gyro: GyroSteering) = synchronized(main) {
        if (stopped || gyroGeneration == gyro.calibrationGeneration) return@synchronized
        gyroGeneration = gyro.calibrationGeneration
        filter.previousReference = GravityReference.UNAVAILABLE
        nextGyroObservationNs = 0
        val row = calibration.next()
        calibration[row, 0] = at
        calibration[row, 1] = gyroGeneration
        calibration[row, 2] = gyro.calibrationReason.ordinal.toLong()
        calibration[row, 3] = if (gyro.calibrated) 1 else 0
    }

    private fun pose(atNs: Long, sample: RotationSample, armed: Boolean) {
        if (!filter.periodic && filter.gravityReference == filter.previousReference) return
        filter.previousReference = filter.gravityReference
        nextGyroObservationNs = atNs + 1_000_000_000
        val row = gyroPose.next()
        gyroPose[row, 0] = atNs / 1000
        gyroPose[row, 1] = sample.timestamp / 1000
        gyroPose[row, 2] = gyroGeneration
        gyroPose[row, 3] = filter.gravityReference.ordinal.toLong()
        gyroPose[row, 4] = if (filter.valid) (filter.rawDegrees * 1_000).roundToLong() else Long.MIN_VALUE
        gyroPose[row, 5] = (filter.output.takeIf { filter.valid } ?: 0.0).times(1_000_000).roundToLong()
        gyroPose[row, 6] = if (filter.gravityDegrees.isFinite()) (filter.gravityDegrees * 1_000).roundToLong() else Long.MIN_VALUE
        gyroPose[row, 7] = (filter.sampleProjection * 1_000_000).roundToLong()
        gyroPose[row, 8] = if (armed) 1 else 0
        gyroPose[row, 9] = (filter.centerProjection * 1_000_000).roundToLong()
    }
    private var evaluations = 0L
    private var newEvaluations = 0L
    private var noMailboxIdentity = 0L
    private var superseded = 0L
    private var consumedSubscription = 0L
    private var consumedOrdinal = 0L
    private var lastEvaluationNs = 0L
    private var lastPublishedSensorNs = 0L
    private var publishedWithoutEvaluation = 0L
    private var fallbackCount = 0L
    private var fallbackAttempts = 0L
    private var previousFallback = 0L
    @Volatile private var mainConsumeUs = 0L
    @Volatile private var mainPublicationUs = 0L
    @Volatile private var mainFallbackUs = 0L
    @Volatile private var fallbackLateUs = 0L
    private val boundaries = Tail("boundary", 4, 64)
    private val touchIncidents = Tail("touch_freshness", 31, 8)
    private var sensorType = -1
    private var minDelay = 0
    private var maxDelay = 0
    private var fifoReserved = 0
    private var fifoMax = 0
    private var reportingMode = -1
    private var requestedUs = 0

    private class SendPopulation(mode: String, phase: String) {
        val ages = Summary("$mode/$phase", "snapshot-age", "sensor-age")
        var sent = 0L
        val publication = LongArray(3)
        val measurement = LongArray(3)

    }
    private val phases = DrivePhase.entries.map { it.name.lowercase() } + listOf("neutral", "armed")
    private val sender = Any()
    private val populations = (listOf("touch", "gyro") + "unknown").flatMap { mode -> phases.map { SendPopulation(mode, it) } }
    private var session = 0L
    private var lastPopulation = -1
    private var lastPublication = 0L
    private var lastPublicationId = 0L
    private var lastMeasurement = 0L
    private var selectedInCapture = 0L
    private var readSession = 0L
    private var senderRead = 0L
    private var previousSenderRead = 0L
    private var previousSenderSubmit = 0L
    private var sentInCapture = 0L
    private val sendBoundaries = Tail("sender_boundary", 4, 32)
    private val incidents = Tail("freshness", 31, 16)
    @Volatile private var stopped = false
    private var stoppedUs = 0L

    fun sensor(at: Long, id: Long, timestampNs: Long, sample: RotationSample?, armed: Boolean) = synchronized(motion) {
        if (stopped) return@synchronized
        if (at < startedUs || id < subscription) {
            expiredCallbacks++
            return@synchronized
        }
        if (id != subscription) {
            continuityBreaks++
            subscription = id
            firstOrdinal = distinct + 1
            motionPreviousNs = 0
            motionPreviousCallback = 0
            allPreviousCallback = 0
            lastArmedMeasurementNs = 0
            lastArmedCallbackUs = 0
        }
        if (!armed) {
            lastArmedMeasurementNs = 0
            lastArmedCallbackUs = 0
        }
        sensorCallbacks++
        sensorCallbackUs = at
        if (allPreviousCallback != 0L) motion.metrics[3].add(at - allPreviousCallback)
        allPreviousCallback = at
        val duplicate = timestampNs > 0 && timestampNs == motionPreviousNs
        val regressed = timestampNs > 0 && timestampNs < motionPreviousNs
        if (duplicate) duplicates++
        if (regressed) outOfOrder++
        if (sample == null) {
            if (!duplicate && !regressed) invalid++
            return@synchronized
        }
        accepted++
        // Supply an ordinal only for distinct increasing measurements. Production's mailbox
        // acceptance after a null callback remains independent of diagnostic classification.
        if (duplicate || regressed) return@synchronized
        if (motionPreviousNs != 0L) {
            motion.metrics[0].add((timestampNs - motionPreviousNs) / 1000)
            motion.metrics[1].add(at - motionPreviousCallback)
        }
        motion.metrics[2].add(at - timestampNs / 1000)
        if (armed) {
            if (lastArmedMeasurementNs != 0L) {
                armedMotion.metrics[0].add((timestampNs - lastArmedMeasurementNs) / 1000)
                armedMotion.metrics[1].add(at - lastArmedCallbackUs)
            }
            armedMotion.metrics[2].add(at - timestampNs / 1000)
            armedDistinct++
            lastArmedMeasurementNs = timestampNs
            lastArmedCallbackUs = at
        }
        lastValidSensorUs = timestampNs / 1000
        if (distinct++ == 0L) sensorFirstUs = at
        sensorLastUs = at
        motionPreviousNs = timestampNs
        motionPreviousCallback = at
        sample.capture = this
        sample.callbackUs = at
        sample.captureOrdinal = distinct
        sample.firstCaptureOrdinal = firstOrdinal
        sample.subscription = id
    }

    fun capabilities(type: Int, min: Int, max: Int, reserved: Int, fifo: Int, mode: Int, request: Int) =
        synchronized(main) {
            if (stopped) return@synchronized
            sensorType = type
            minDelay = min
            maxDelay = max
            fifoReserved = reserved
            fifoMax = fifo
            reportingMode = mode
            requestedUs = request
        }

    fun evaluated(sample: RotationSample, atNs: Long, durationUs: Long, armed: Boolean = false) = synchronized(main) {
        if (stopped) return@synchronized
        filter.trackGravity()
        pose(atNs, sample, armed)
        evaluations++
        if (sample.capture !== this) {
            noMailboxIdentity++
        } else if (sample.captureOrdinal > consumedOrdinal) {
            newEvaluations++
            val missed = if (sample.subscription == consumedSubscription) sample.captureOrdinal - consumedOrdinal - 1
                else sample.captureOrdinal - sample.firstCaptureOrdinal
            superseded += missed
            consumedSubscription = sample.subscription
            consumedOrdinal = sample.captureOrdinal
            val at = atNs / 1000
            main.metrics[0].add(at - sample.callbackUs)
            main.metrics[1].add(at - sample.timestamp / 1000)
            mainConsumeUs = at
        }
        main.metrics[2].add(durationUs)
        if (lastEvaluationNs != 0L) main.metrics[3].add((atNs - lastEvaluationNs) / 1000)
        lastEvaluationNs = atNs
        if (filter.valid) {
            filterSteps[filter.timeStep]++
            if (maxOf(abs(filter.target), abs(filter.output)) >= .05)
                main.metrics[4].add((abs(filter.target - filter.output) * 1_000_000).roundToLong())
        }
    }

    fun touch(at: Long, age: Long, duration: Long, stale: Boolean, requestsPublication: Boolean) = synchronized(main) {
        if (stopped) return@synchronized
        touchEvents++
        if (stale) staleTouchEvents++
        if (requestsPublication) touchPublicationRequests++
        touchAtUs = at
        touchAgeUs = age
        touch.metrics[0].add(age)
        touch.metrics[1].add(duration)
    }

    fun fallback(at: Long, uptimeMs: Long, dueUptimeMs: Long, publish: Boolean) = synchronized(main) {
        if (stopped) return@synchronized
        fallbackCount++
        if (publish) fallbackAttempts++
        if (previousFallback != 0L) main.metrics[7].add(at - previousFallback)
        previousFallback = at
        mainFallbackUs = at
        val late = (uptimeMs - dueUptimeMs).coerceAtLeast(0) * 1000
        fallbackLateUs = late
        main.metrics[8].add(late)
    }

    fun publication(source: PublicationSource, entered: Long, ended: Long, published: PhoneSnapshot?) = synchronized(main) {
        if (stopped) return@synchronized
        val index = source.ordinal
        attempts[index]++
        publications[index].metrics[0].add(ended - entered)
        if (published == null) return@synchronized
        successes[index]++
        val at = published.diagnosticPublicationUs
        if (mainPublicationUs != 0L) main.metrics[5].add(at - mainPublicationUs)
        mainPublicationUs = at
        if (published.gyro) {
            val ns = published.diagnosticSensorNs
            referenced[identity(ns, lastPublishedSensorNs)]++
            if (ns > 0 && published.diagnosticSensorConsumedUs == 0L) publishedWithoutEvaluation++
            if (ns > lastPublishedSensorNs) lastPublishedSensorNs = ns
            if (ns > 0) main.metrics[6].add(at - ns / 1000)
        }
    }

    fun boundary(kind: InputBoundary, at: Long, a: Long, b: Long = 0) = synchronized(main) {
        if (stopped) return@synchronized
        val row = boundaries.next()
        boundaries[row, 0] = at
        boundaries[row, 1] = kind.ordinal.toLong()
        boundaries[row, 2] = a
        boundaries[row, 3] = b
        if (kind == InputBoundary.ACTIVITY) previousFallback = 0
        if (kind == InputBoundary.MODE || kind == InputBoundary.ACTIVITY || kind == InputBoundary.INTERACTIVE)
            lastEvaluationNs = 0
    }

    fun selected(id: Long, at: Long) = synchronized(sender) {
        if (stopped || at < startedUs) return@synchronized
        if (id != readSession) {
            readSession = id
            senderRead = 0
            previousSenderSubmit = 0
        }
        selectedInCapture++
        previousSenderRead = senderRead
        senderRead = at
    }

    fun sent(id: Long, sequence: Long, at: Long, submitted: Long, p: PhoneSnapshot, plan: SendPlan) = synchronized(sender) {
        if (stopped || at < startedUs) return@synchronized
        sentInCapture++
        val phase = when {
            plan.armed && !plan.stop && !plan.suspend && !plan.withoutInput && plan.phase == DrivePhase.DRIVING -> phases.lastIndex
            plan.phase == DrivePhase.DRIVING && !plan.armed -> phases.size - 2
            else -> plan.phase?.ordinal ?: phases.size - 2
        }
        val mode = if (p.publicationId == 0L) 2 else if (p.gyro) 1 else 0
        val index = mode * phases.size + phase
        if (id != session || index != lastPopulation) {
            if (id != session) {
                lastPublication = 0
                lastPublicationId = 0
                lastMeasurement = 0
            }
            session = id
            lastPopulation = index
            val row = sendBoundaries.next()
            sendBoundaries[row, 0] = at
            sendBoundaries[row, 1] = id
            sendBoundaries[row, 2] = sequence
            sendBoundaries[row, 3] = index.toLong()
        }
        val population = populations[index]
        population.sent++
        val publication = p.diagnosticPublicationUs
        val publicationKind = when {
            publication < startedUs || publication <= 0 || p.publicationId <= 0 -> 2
            publication == lastPublication -> identity(p.publicationId, lastPublicationId)
            else -> identity(publication, lastPublication)
        }
        population.publication[publicationKind]++
        if (publicationKind == 0) {
            lastPublication = publication
            lastPublicationId = p.publicationId
        }
        if (p.diagnosticPublicationUs >= startedUs && p.diagnosticPublicationUs > 0)
            population.ages.metrics[0].add(at - p.diagnosticPublicationUs)
        else population.ages.metrics[0].add(-1)
        if (p.gyro) {
            val ns = p.diagnosticSensorNs
            population.measurement[identity(ns, lastMeasurement)]++
            if (ns > lastMeasurement) lastMeasurement = ns
            population.ages.metrics[1].add(if (ns > 0) at - ns / 1000 else -1)
        }
        previousSenderSubmit = submitted
    }

    fun incident(id: Long, d: FreshnessDecision, wake: Long = 0, seq: Long = 0, late: Long = -1) {
        if (wake == 0L) synchronized(main) {
            if (!stopped) retain(touchIncidents, id, d, wake, seq, late, 0, 0)
        } else synchronized(sender) {
            if (!stopped) retain(incidents, id, d, wake, seq, late, previousSenderRead, previousSenderSubmit)
        }
    }

    private fun retain(tail: Tail, id: Long, d: FreshnessDecision, wake: Long, seq: Long, late: Long, priorRead: Long, priorSend: Long) {
        val p = d.snapshot
        val row = tail.next()
        tail[row, 0] = id
        tail[row, 1] = d.reason.ordinal.toLong()
        tail[row, 2] = d.basisUs
        tail[row, 3] = d.decisionUs
        tail[row, 4] = d.epoch
        tail[row, 5] = d.generation
        tail[row, 6] = d.command
        tail[row, 7] = seq
        tail[row, 8] = wake
        tail[row, 9] = late
        tail[row, 10] = p.publicationId
        tail[row, 11] = p.producedUs
        tail[row, 12] = p.sensorUs
        tail[row, 13] = p.diagnosticPublicationUs
        tail[row, 14] = sensorCallbackUs
        tail[row, 15] = mainConsumeUs
        tail[row, 16] = mainPublicationUs
        tail[row, 17] = mainFallbackUs
        tail[row, 18] = priorRead
        tail[row, 19] = priorSend
        tail[row, 20] = p.diagnosticSensorCallbackUs
        tail[row, 21] = p.diagnosticSensorConsumedUs
        tail[row, 22] = p.disabledReason.ordinal.toLong()
        tail[row, 23] = p.steeringUs
        tail[row, 24] = lastValidSensorUs
        tail[row, 25] = fallbackLateUs
        tail[row, 26] = touchAtUs
        tail[row, 27] = touchAgeUs
        tail[row, 28] = (if (p.gyro) 1L else 0L) or (if (p.enabled) 2L else 0L) or (if (p.sensorReady) 4L else 0L)
        tail[row, 29] = p.armGeneration
        tail[row, 30] = p.recoveryEpoch
    }

    fun stop(at: Long) {
        stoppedUs = at
        stopped = true
    }

    fun write(out: Writer) {
        check(stopped)
        out.appendLine("input_schema,1")
        out.appendLine("input_gyro_reference,relative-quaternion-twist,diagnostic-gravity-projection,1000000,250000")
        out.appendLine("input_capture,$startedUs,$stoppedUs,${(stoppedUs - startedUs).coerceAtLeast(0)}")
        // Drain in-flight writers, then serialize without keeping an export lock.
        // Every producer rechecks the sealed state under its lane lock.
        synchronized(motion) { }
        synchronized(main) { }
        synchronized(sender) { }

        out.appendLine("input_sensor_coverage,$sensorCallbacks,$accepted,$distinct,$invalid,$duplicates,$outOfOrder,$continuityBreaks,$sensorFirstUs,$sensorLastUs,$expiredCallbacks,$armedDistinct")
        motion.write(out)
        armedMotion.write(out)
        out.appendLine("input_sensor_capabilities,$sensorType,$requestedUs,$minDelay,$maxDelay,$fifoReserved,$fifoMax,$reportingMode")
        out.appendLine("input_evaluations,$evaluations,$newEvaluations,${evaluations - newEvaluations - noMailboxIdentity},$noMailboxIdentity,$superseded,${distinct - newEvaluations - superseded}")
        out.appendLine("input_filter_steps,${filterSteps.joinToString(",")}")
        out.appendLine("input_publication_measurements,${referenced.joinToString(",")},$publishedWithoutEvaluation")
        out.appendLine("input_fallback,$fallbackCount,$fallbackAttempts,${fallbackCount - fallbackAttempts},${successes[PublicationSource.FALLBACK.ordinal]}")
        main.write(out)
        out.appendLine("input_touch,$touchEvents,$staleTouchEvents,$touchPublicationRequests")
        touch.write(out)
        publications.forEachIndexed { index, summary ->
            out.appendLine("input_publication,${PublicationSource.entries[index]},${attempts[index]},${successes[index]}")
            summary.write(out)
        }
        boundaries.write(out)
        calibration.write(out)
        gyroPose.write(out)
        touchIncidents.write(out)
        out.appendLine("input_sender_coverage,$selectedInCapture,$sentInCapture,${selectedInCapture - sentInCapture}")
        populations.forEachIndexed { index, population ->
            if (population.sent > 0) {
                val mode = when (index / phases.size) { 0 -> "touch"; 1 -> "gyro"; else -> "unknown" }
                out.appendLine("input_sender,$index,$mode,${phases[index % phases.size]},${population.sent},${population.publication.joinToString(",")},${population.measurement.joinToString(",")}")
                population.ages.write(out)
            }
        }
        sendBoundaries.write(out)
        incidents.write(out)
    }

    private fun identity(value: Long, previous: Long): Int = when {
        value <= 0 || value < previous -> 2
        value == previous -> 1
        else -> 0
    }
}
