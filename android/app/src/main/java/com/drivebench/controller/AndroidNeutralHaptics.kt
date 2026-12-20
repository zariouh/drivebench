package com.drivebench.controller

import android.content.Context
import android.media.AudioAttributes
import android.os.*
import android.provider.Settings
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicBoolean

/** Worker-owned compatibility output with local diagnostics; never touches driving values. */
class AndroidNeutralHaptics(context: Context, initialSettings: NeutralHapticSettings=NeutralHapticSettings()) {
    private val app=context.applicationContext
    private var thread: HandlerThread?=null
    private var handler: Handler?=null
    @Volatile private var queue: HapticPulseQueue?=null
    // These fields are owned solely by the haptic worker.
    private var vibrator: Vibrator?=null
    private var effect: VibrationEffect?=null
    private val singles = arrayOfNulls<VibrationEffect>(HandbrakeStrength.entries.size)
    private val holds = arrayOfNulls<VibrationEffect>(HandbrakeStrength.entries.size)
    private var handbrakeEffect: VibrationEffect? = null
    private var renewal: Runnable? = null
    private val handbrakeToken = Any()
    private var handbrakePlaying = false
    @Volatile private var confirmedAt = 0L
    private val handbrakeGeneration = AtomicLong()
    @Volatile private var preferences=initialSettings.normalized()
    @Volatile var capabilities=HapticCapabilities()
        private set
    private var system=HapticSystemState()
    private var apiRequests=0L
    private var setupError=""
    private var settingsError=""
    private val queued=AtomicLong(0)
    private val testGeneration=AtomicLong(0)
    private val testPending=AtomicBoolean(false)
    @Volatile private var state="Vibration worker starting"
    val status: String get()="$state; queued=${queued.get()}"
    private val main=Handler(Looper.getMainLooper())
    private val output=HapticOutputDispatcher { route -> send(route, checkNotNull(effect)) }
    private val handbrakeOutput = HapticOutputDispatcher { route -> send(route, checkNotNull(handbrakeEffect)) }
    private val touchAudio=AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ASSISTANCE_SONIFICATION)
        .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build()
    private val gameAudio=AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_GAME)
        .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION).build()

    fun start() {
        if(thread!=null) return
        val worker=HandlerThread("DriveBenchHaptics").also { it.start() }
        val owner=Handler(worker.looper)
        thread=worker;handler=owner
        queue=HapticPulseQueue({SystemClock.elapsedRealtime()},{owner.post(it)},{current->play(current)})
        owner.post { initializeMotor();readPolicy();updateStatus(if(vibrator!=null) "Ready" else "No usable motor") }
    }
    private fun initializeMotor() {
        try {
                @Suppress("DEPRECATION")
                val motor=if(Build.VERSION.SDK_INT>=31) app.getSystemService(VibratorManager::class.java)?.defaultVibrator
                    else app.getSystemService(Context.VIBRATOR_SERVICE) as? Vibrator
                if(motor?.hasVibrator()==true) {
                    capabilities=HapticCapabilities(true,true,motor.hasAmplitudeControl())
                    vibrator=motor;rebuildEffect();setupError=""
                    val adjustable = capabilities.amplitudeControl
                    for (level in HandbrakeStrength.entries) {
                        singles[level.ordinal] = if (adjustable) VibrationEffect.createOneShot(15L, level.pulseAmplitude)
                            else VibrationEffect.createOneShot(level.fixedPulseMs, VibrationEffect.DEFAULT_AMPLITUDE)
                        // Four 24 ms cycles per renewal on fixed-output motors. Never repeat in hardware.
                        val on = level.fixedOnMs
                        val off = 24L - on
                        holds[level.ordinal] = if (adjustable) VibrationEffect.createOneShot(96L, level.holdAmplitude)
                            else VibrationEffect.createWaveform(longArrayOf(0, on, off, on, off, on, off, on), -1)
                    }
                } else { vibrator=null;effect=null;capabilities=HapticCapabilities(ready=true);setupError="No vibrator reported" }
        } catch(error: RuntimeException) {
            vibrator=null;effect=null;capabilities=HapticCapabilities(ready=true);setupError=error.javaClass.simpleName
        }
    }
    private fun rebuildEffect() {
        effect=preferences.pulse(capabilities)?.let { VibrationEffect.createOneShot(it.durationMs.toLong(),it.amplitude) }
    }
    fun configure(value: NeutralHapticSettings) {
        val next=value.normalized()
        if(preferences==next) return
        preferences=next
        invalidate()
        handler?.post { rebuildEffect();updateStatus(if(preferences.enabled) "Settings applied" else "Disabled in DriveBench") }
    }
    private fun readPolicy() {
        settingsError=""
        fun setting(key: String,default: Int)=try { Settings.System.getInt(app.contentResolver,key,default) }
            catch(error: RuntimeException) { settingsError=error.javaClass.simpleName;default }
        system=HapticSystemState(setting("vibrate_on",1),setting(Settings.System.HAPTIC_FEEDBACK_ENABLED,1),
            setting("haptic_feedback_intensity",-1),setting("hardware_haptic_feedback_intensity",-1),setting("media_vibration_intensity",-1))
    }
    private fun updateStatus(result: String) {
        val motor=if(vibrator!=null) "available" else "unavailable"
        state="Motor $motor; ${HapticOutputPolicy.select(Build.VERSION.SDK_INT,system).label}; $result; API requests=$apiRequests; " +
            "pulse=${preferences.durationMs} ms, intensity=${if(capabilities.amplitudeControl) preferences.intensity.name.lowercase() else "device default"}; " +
            "system(overall=${system.master}, touch=${system.touchEnabled}, touch strength=${system.touchIntensity}, hardware=${system.hardwareIntensity}, media=${system.mediaIntensity}; -1=default)" +
            (if(setupError.isEmpty()) "" else "; setup error=$setupError") +
            (if(settingsError.isEmpty()) "" else "; settings read error=$settingsError")
    }
    fun refresh(onComplete: () -> Unit = {}) {
        val owner=handler ?: run { main.post(onComplete);return }
        if(!owner.post {
            try { if(vibrator==null) initializeMotor();readPolicy();updateStatus(if(vibrator!=null) "Ready" else "No usable motor") }
            finally { main.post(onComplete) }
        }) main.post(onComplete)
    }
    fun request() { if(queue!=null) { queued.incrementAndGet();queue?.request() } }
    // Confirmed by the existing cockpit readout, independent of MOVE frequency.
    internal fun confirmHandbrake() { confirmedAt = SystemClock.elapsedRealtime() }

    internal fun requestHandbrake(mode: HandbrakeVibration, strength: HandbrakeStrength,
                                  preview: Boolean = false) {
        if (mode == HandbrakeVibration.OFF) return cancelHandbrake()
        val worker = handler ?: return
        val generation = handbrakeGeneration.incrementAndGet()
        val at = SystemClock.elapsedRealtime()
        confirmedAt = at
        worker.removeCallbacksAndMessages(handbrakeToken)
        val continuous = mode == HandbrakeVibration.CONTINUOUS
        val request = object : Runnable {
            var first = true
            override fun run() {
                if (generation != handbrakeGeneration.get()) return
                if (first) stopHandbrake()
                handbrakeEffect = if (continuous) holds[strength.ordinal] else singles[strength.ordinal]
                if (vibrator == null || handbrakeEffect == null) return
                val result = handbrakeOutput.request(Build.VERSION.SDK_INT, system) {
                    val now = SystemClock.elapsedRealtime()
                    generation == handbrakeGeneration.get() &&
                        if (first) now - at in 0..HapticPulseQueue.MAX_AGE_MS
                        else now - confirmedAt in 0..220L
                }
                if (!result.returned) return stopHandbrake()
                handbrakePlaying = true
                first = false
                if (continuous && !preview && generation == handbrakeGeneration.get()) {
                    renewal = this
                    val interval = if (capabilities.amplitudeControl) 84L else 96L
                    worker.postAtTime(this, handbrakeToken, SystemClock.uptimeMillis() + interval)
                }
            }
        }
        worker.postAtTime(request, handbrakeToken, SystemClock.uptimeMillis())
    }

    internal fun cancelHandbrake() {
        handbrakeGeneration.incrementAndGet()
        handler?.let { worker ->
            worker.removeCallbacksAndMessages(handbrakeToken)
            worker.postAtFrontOfQueue { stopHandbrake() }
        }
    }

    private fun stopHandbrake() {
        renewal = null
        if (handbrakePlaying) cancelMotor()
        handbrakePlaying = false
    }

    private fun cancelMotor() {
        try { vibrator?.cancel() } catch (_: RuntimeException) {}
    }
    fun test(onComplete: () -> Unit) {
        val owner=handler ?: run { main.post(onComplete);return }
        if(!testPending.compareAndSet(false,true)) { main.post(onComplete);return }
        val generation=testGeneration.get()
        queued.incrementAndGet()
        val posted=owner.post {
            try {
                if(vibrator==null) initializeMotor()
                readPolicy()
                // A manual test has its own cancellation token and no queued replay.
                play { testGeneration.get()==generation }
            } finally { testPending.set(false);main.post(onComplete) }
        }
        if(!posted) { testPending.set(false);main.post(onComplete) }
    }
    fun invalidate() {
        testGeneration.incrementAndGet()
        queue?.invalidate()
        handler?.post { if (!handbrakePlaying) cancelMotor() }
    }
    fun close() {
        testGeneration.incrementAndGet()
        queue?.close();queue=null
        handbrakeGeneration.incrementAndGet()
        handler?.post { cancelMotor() }
        thread?.quitSafely();thread=null;handler=null
        // No join, sleep or vibration service call on the UI/input owner.
    }
    private fun play(current: () -> Boolean) {
        if(!preferences.enabled) { updateStatus("Disabled in DriveBench");return }
        if(vibrator==null || effect==null) { updateStatus("No usable motor");return }
        val result=output.request(Build.VERSION.SDK_INT,system) {
            if (!preferences.enabled || !current()) false else {
                // Give the pedal its normal pulse, then resume only a still-live hold.
                if (handbrakePlaying) {
                    cancelMotor()
                    handbrakePlaying = false
                    renewal?.let { task ->
                        handler?.removeCallbacks(task)
                        handler?.postAtTime(task, handbrakeToken, SystemClock.uptimeMillis() + preferences.durationMs)
                    }
                }
                true
            }
        }
        if(result.returned) apiRequests++
        updateStatus(when {
            result.returned->"Request returned (motor playback unconfirmed)"
            result.stale->"Expired/cancelled request dropped"
            else->"Request error: ${result.error}; will retry next request"
        })
        // A transient request error does not permanently disable a working motor.
    }
    private fun send(route: HapticOutputRoute, pulse: VibrationEffect) {
        val motor=checkNotNull(vibrator)
        if(Build.VERSION.SDK_INT>=33) {
            val usage=if(route==HapticOutputRoute.TOUCH) VibrationAttributes.USAGE_TOUCH else VibrationAttributes.USAGE_PHYSICAL_EMULATION
            motor.vibrate(pulse,VibrationAttributes.Builder().setUsage(usage).build())
        } else {
            @Suppress("DEPRECATION")
            motor.vibrate(pulse,if(route==HapticOutputRoute.TOUCH)touchAudio else gameAudio)
        }
    }
}
