package com.drivebench.controller

import android.app.Activity
import android.app.Application
import android.app.KeyguardManager
import android.content.Intent
import android.os.Bundle
import android.os.Debug
import android.os.ParcelFileDescriptor
import android.os.Process
import android.os.PowerManager
import android.os.SystemClock
import android.util.Base64
import android.view.InputDevice
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import java.io.File
import kotlin.math.sin

/** The emulator generates touch input through Android's InputDispatcher and pairs with a real test Receiver. */
class ArtRuntimeTrial : ConnectionLifecycleSmoke() {
    private lateinit var args: Bundle

    override fun onCreate(arguments: Bundle) {
        args = arguments
        super.onCreate(arguments)
    }

    override fun onStart() {
        if (args.getString("input") == "lifecycle") {
            super.onStart()
            return
        }
        try {
            val input = args.getString("input")
            val component = input == "sender-component" || input == "gyro-component"
            when {
                component -> runComponentTrial()
                input == "transport" -> runTransportTrial()
                else -> runTrial()
            }
            finish(Activity.RESULT_OK, Bundle().apply {
                putString("stream", if (component) "\nPASS Android ART component trial\n" else "\nPASS authenticated Android ART trial\n")
            })
        } catch (failure: Exception) {
            finish(Activity.RESULT_CANCELED, Bundle().apply {
                putString("stream", "\nFAIL Android ART trial: ${failure.javaClass.simpleName}: ${failure.message}\n")
            })
        }
    }

    /** Exercise the actual transport with a synthetic, test-owned input publisher. */
    private fun runTransportTrial() {
        check(BuildConfig.ART_ENGINEERING && BuildConfig.MINIMAL_DIAGNOSTICS && BuildConfig.WIFI_LOW_LATENCY)
        val seconds = checkNotNull(args.getString("seconds")).toInt()
        require(seconds in 20..1800)
        val directory = File(targetContext.filesDir, "art-trial").apply { mkdirs() }
        val latency = AndroidLatencyTrace()
        val trace = ArtLabTrace()
        val link = PhoneLink(targetContext, latency)
        val owner = Any()
        val invitation = link.parseInvitation(checkNotNull(args.getString("pairing")))
        val launch = SystemClock.elapsedRealtimeNanos()
        runOnMainSync {
            link.attachUi(owner) {}
            link.setInteractive(owner, true)
            link.selectTransport(invitation.transport)
            link.connectInvitation(invitation)
        }
        var samples = 0L
        fun publish(controls: Controls) {
            val now = SystemClock.elapsedRealtimeNanos() / 1_000
            val view = link.view
            link.publish(PhoneSnapshot(controls = controls, producedUs = now, steeringUs = now,
                enabled = true, armGeneration = view.armGeneration, recoveryEpoch = view.epoch, publicationId = ++samples))
        }
        try {
            val activation = SystemClock.uptimeMillis() + 20_000
            while (link.view.phase != DrivePhase.DRIVING && SystemClock.uptimeMillis() < activation) {
                publish(Controls())
                SystemClock.sleep(16)
            }
            check(link.view.phase == DrivePhase.DRIVING) {
                val failed = link.connectionExport().lastPairingFailure
                "Transport activation timed out: stage=${link.view.stage}, connected=${link.view.connected}, " +
                    "sync=${link.view.sync}, phase=${link.view.phase}, pairingFailure=${failed?.step}/${failed?.outcome}"
            }
            samples = 0
            latency.start("API 35 emulator; test-owned neutral and synthetic input", UdpRate.BASELINE.hz, minimal = true)
            val before = Debug.getRuntimeStats()
            val cpuStart = Process.getElapsedCpuTime()
            val start = SystemClock.elapsedRealtimeNanos()
            ArtLabTrace.active = trace
            try {
                while (SystemClock.elapsedRealtimeNanos() - start < seconds * 1_000_000_000L) {
                    publish(Controls((sin(samples * .043) * .65).toFloat()))
                    SystemClock.sleep(16)
                }
            } finally {
                ArtLabTrace.active = null
            }
            val end = SystemClock.elapsedRealtimeNanos()
            val cpu = Process.getElapsedCpuTime() - cpuStart
            val after = Debug.getRuntimeStats()
            val endView = link.view
            File(directory, "trial.txt").bufferedWriter().use { report ->
                report.appendLine("source=${BuildConfig.SOURCE_REVISION} process=${Process.myPid()} start_boottime_us=${start/1000} end_boottime_us=${end/1000}")
                report.appendLine("process_cpu_ms=$cpu component=transport samples=$samples authenticated_udp=true")
                report.appendLine("launch_to_arm_ms=${(start-launch)/1_000_000}")
                report.appendLine("session_end=${endView.stage}/${endView.phase}/${endView.reason}")
                for (name in after.keys.sorted()) {
                    val change = after[name]?.toLongOrNull()?.let { value -> before[name]?.toLongOrNull()?.let(value::minus) }
                    if (change != null) report.appendLine("$name=$change")
                }
            }
            File(directory, "compact.csv").bufferedWriter().use { checkNotNull(latency.stop()).write(it) }
            File(directory, "stages.csv").bufferedWriter().use(trace::write)
            for (name in listOf("compact.csv", "trial.txt", "stages.csv")) exportFile(File(directory, name))
            check(endView.armed) { "The transport ended outside driving: ${endView.stage}/${endView.reason}" }
        } finally {
            runOnMainSync {
                link.detachUi(owner)
                link.disconnect()
            }
        }
        await("transport retirement") { !link.connectionActive }
    }

    // Runs actual helpers on ART without opening a connection or transmitting prepared bytes.
    private fun runComponentTrial() {
        check(BuildConfig.ART_ENGINEERING && BuildConfig.MINIMAL_DIAGNOSTICS && BuildConfig.WIFI_LOW_LATENCY)
        val seconds = checkNotNull(args.getString("seconds")).toInt()
        require(seconds in 20..1800)
        val gyroOnly = args.getString("input") == "gyro-component"
        val directory = File(targetContext.filesDir, "art-trial").apply { mkdirs() }
        val trace = ArtLabTrace()
        val key = ByteArray(32)
        val gyro = GyroSteering()
        val before = Debug.getRuntimeStats()
        val cpuStart = Process.getElapsedCpuTime()
        val start = SystemClock.elapsedRealtimeNanos()
        check(gyro.center(RotationSample(Quaternion(0.0, 0.0, 0.0, 1.0), start), start))
        var samples = 0L
        var lastSlot = 0L
        var observable = 0
        runPacedUdpSender({ UdpRate.BASELINE }) { woke, due ->
            val now = SystemClock.elapsedRealtimeNanos()
            if (now - start >= seconds * 1_000_000_000L) return@runPacedUdpSender false
            samples++
            val at = now / 1_000
            if (lastSlot != 0L) trace.add(ArtLabTrace.Stage.COMPONENT_SLOT_GAP, at, at - lastSlot)
            lastSlot = at
            if (due != 0L) trace.add(ArtLabTrace.Stage.SENDER_WAKE_LATENESS, at, (woke - due) / 1_000)
            if (gyroOnly) {
                val angle = .20 * sin(samples * .043)
                val q = Quaternion(0.0, 0.0, sin(angle / 2), kotlin.math.cos(angle / 2))
                observable = observable xor gyro.sample(RotationSample(q, now), now).toBits()
                trace.elapsed(ArtLabTrace.Stage.GYRO_CALCULATION, at)
            } else {
                val controls = Controls((sin(samples * .043) * .65).toFloat())
                val bytes = LanWire.input(1, samples, 1, key, PhoneSnapshot(controls, at, at), at,
                    armed = true, stop = false, suspend = false, buttonProtocol = true)
                observable = observable xor bytes.last().toInt()
                trace.elapsed(ArtLabTrace.Stage.PACKET_ENCODING, at)
            }
            true
        }
        val end = SystemClock.elapsedRealtimeNanos()
        val after = Debug.getRuntimeStats()
        val cpu = Process.getElapsedCpuTime() - cpuStart
        check(samples >= seconds * 30) { "Test runtime did not complete the intended component workload" }
        File(directory, "stages.csv").bufferedWriter().use(trace::write)
        File(directory, "trial.txt").bufferedWriter().use { report ->
            report.appendLine("source=${BuildConfig.SOURCE_REVISION} process=${Process.myPid()} start_boottime_us=${start/1000} end_boottime_us=${end/1000}")
            report.appendLine("process_cpu_ms=$cpu component=${args.getString("input")} samples=$samples observed_digest=$observable socket_sends=0")
            for (name in after.keys.sorted()) {
                val delta = after[name]?.toLongOrNull()?.let { value -> before[name]?.toLongOrNull()?.let(value::minus) }
                if (delta != null) report.appendLine("$name=$delta")
            }
        }
        exportFile(File(directory, "trial.txt"))
        exportFile(File(directory, "stages.csv"))
    }

    private fun runTrial() {
        check(BuildConfig.ART_ENGINEERING && BuildConfig.MINIMAL_DIAGNOSTICS && BuildConfig.WIFI_LOW_LATENCY)
        val seconds = checkNotNull(args.getString("seconds")).toInt()
        require(seconds in 20..1800)
        val capture = if (args.getString("stages") == "off") null else ArtLabTrace()
        val directory = File(targetContext.filesDir, "art-trial").apply { mkdirs() }
        val gyro = args.getString("input") == "gyro"
        val application = targetContext.applicationContext as Application
        val activities = CockpitActivityTracker()
        application.registerActivityLifecycleCallbacks(activities)
        runOnMainSync { PhoneConnection.mode = if (gyro) DrivingMode.GYRO else DrivingMode.TOUCH }
        val beforeLaunch = SystemClock.elapsedRealtimeNanos()
        startActivitySync(Intent(targetContext, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        val launched = SystemClock.elapsedRealtimeNanos()
        val link = PhoneConnection.link(targetContext)
        val keyguard = targetContext.getSystemService(KeyguardManager::class.java)
        val power = targetContext.getSystemService(PowerManager::class.java)
        var focusedCockpit: MainActivity? = null
        try {
            await("visible Activity before pairing (locked=${keyguard.isKeyguardLocked}, interactive=${power.isInteractive})") {
                runOnMainSync { focusedCockpit = activities.resumed?.takeIf { it.hasWindowFocus() } }
                focusedCockpit != null
            }
        } catch (failure: IllegalStateException) {
            val focus = shellOutput("dumpsys window displays").lineSequence()
                .filter { "mCurrentFocus" in it || "mFocusedApp" in it }.take(4).joinToString("; ") { it.trim() }
            error("${failure.message}; resumed=${activities.resumed != null}; $focus")
        } finally {
            application.unregisterActivityLifecycleCallbacks(activities)
        }
        val cockpit = checkNotNull(focusedCockpit)
        val invitation = checkNotNull(args.getString("pairing"))
        runOnMainSync { cockpit.pair(invitation) }
        val centreLabel = targetContext.getString(R.string.cockpit_recenter)
        val activation = SystemClock.uptimeMillis() + 20_000
        while (link.view.phase != DrivePhase.DRIVING && SystemClock.uptimeMillis() < activation) {
            if (gyro && link.view.connected && !PhoneConnection.gyro.calibrated) {
                runOnMainSync { findView(cockpit.window.decorView) { it.contentDescription == centreLabel }?.performClick() }
            }
            SystemClock.sleep(if (gyro) 175 else 50)
        }
        check(link.view.phase == DrivePhase.DRIVING) {
            val failed = link.connectionExport().lastPairingFailure
            "Activation timed out: stage=${link.view.stage}, connected=${link.view.connected}, " +
                "sync=${link.view.sync}, phase=${link.view.phase}, gyroReady=${PhoneConnection.gyro.calibrated}, " +
                "pairingFailure=${failed?.step}/${failed?.outcome}, errors=${failed?.exceptionTypes}"
        }
        waitForIdleSync()
        val pad = checkNotNull(findView(cockpit.window.decorView) { it is ControllerView })
        val origin = IntArray(2)
        val geometry = IntArray(2)
        runOnMainSync {
            pad.getLocationOnScreen(origin)
            geometry[0] = pad.width
            geometry[1] = pad.height
            PhoneConnection.latency.start("API 35 emulator; authenticated test Receiver", UdpRate.BASELINE.hz, minimal = true)
        }
        check(geometry.all { it > 0 })
        val x = origin[0] + geometry[0] * (if (gyro) .75f else .25f)
        val y = origin[1] + geometry[1] * .53f
        val amplitude = if (gyro) geometry[1] * .18f else geometry[0] * .04f
        val before = Debug.getRuntimeStats()
        val start = SystemClock.elapsedRealtimeNanos()
        val cpuStart = Process.getElapsedCpuTime()
        ArtLabTrace.active = capture
        val frames = try {
            drive(seconds, x, y, amplitude, gyro)
        } finally {
            ArtLabTrace.active = null
        }
        val end = SystemClock.elapsedRealtimeNanos()
        val cpu = Process.getElapsedCpuTime() - cpuStart
        val after = Debug.getRuntimeStats()
        val endView = link.view
        var timing: AndroidLatencyTrace.Run? = null
        runOnMainSync { timing = PhoneConnection.latency.stop() }
        File(directory, "compact.csv").bufferedWriter().use { checkNotNull(timing).write(it) }
        if (capture != null) File(directory, "stages.csv").bufferedWriter().use(capture::write)
        File(directory, "trial.txt").bufferedWriter().use { report ->
            report.appendLine("source=${BuildConfig.SOURCE_REVISION} process=${Process.myPid()} start_boottime_us=${start/1000} end_boottime_us=${end/1000}")
            report.appendLine("launch_to_activity_ms=${(launched-beforeLaunch)/1_000_000} activity_to_armed_ms=${(start-launched)/1_000_000}")
            report.appendLine("process_cpu_ms=$cpu frames_injected=$frames armed_at_end=${link.view.armed} gyro=$gyro")
            report.appendLine("session_end=${endView.stage}/${endView.phase}/${endView.reason}")
            for (key in after.keys.sorted()) {
                val delta = after[key]?.toLongOrNull()?.let { value -> before[key]?.toLongOrNull()?.let(value::minus) }
                if (delta != null) report.appendLine("$key=$delta")
            }
        }
        if (endView.armed && args.getString("train_profile") == "true") collectRuntimeProfile(directory)
        runOnMainSync { cockpit.finishAndRemoveTask() }
        exportFile(File(directory, "compact.csv"))
        exportFile(File(directory, "trial.txt"))
        if (capture != null) exportFile(File(directory, "stages.csv"))
        check(endView.armed) { "The measured session ended outside driving: ${endView.stage}/${endView.reason}" }
        await("task and transport retirement") { !link.connectionActive }
    }

    private class CockpitActivityTracker : Application.ActivityLifecycleCallbacks {
        @Volatile var resumed: MainActivity? = null
            private set

        override fun onActivityResumed(activity: Activity) { if (activity is MainActivity) resumed = activity }
        override fun onActivityPaused(activity: Activity) { if (resumed === activity) resumed = null }
        override fun onActivityCreated(activity: Activity, state: Bundle?) = Unit
        override fun onActivityStarted(activity: Activity) = Unit
        override fun onActivityStopped(activity: Activity) = Unit
        override fun onActivitySaveInstanceState(activity: Activity, state: Bundle) = Unit
        override fun onActivityDestroyed(activity: Activity) = Unit
    }

    private fun shellOutput(command: String): String = ParcelFileDescriptor.AutoCloseInputStream(
        uiAutomation.executeShellCommand(command)
    ).bufferedReader().use { it.readText() }

    private fun collectRuntimeProfile(directory: File) {
        val packageName = targetContext.packageName
        val save = shellOutput("am broadcast -a androidx.profileinstaller.action.SAVE_PROFILE " +
            "-n $packageName/androidx.profileinstaller.ProfileInstallReceiver")
        SystemClock.sleep(2_000)
        val dump = shellOutput("pm dump-profiles --dump-classes-and-methods $packageName")
        val profile = shellOutput("grep -E '^[HSP]*Lcom/drivebench/controller/' " +
            "/data/misc/profman/$packageName-primary.prof.txt | head -600")
        val report = File(directory, "runtime-profile.txt")
        report.writeText(save + dump + profile)
        exportFile(report)
    }

    // Bounded, post-run export also works when Android prohibits run-as for the AOT target.
    private fun exportFile(file: File) = file.inputStream().use { input ->
        val chunk = ByteArray(4096)
        while (true) {
            val count = input.read(chunk)
            if (count < 0) break
            val encoded = Base64.encodeToString(chunk, 0, count, Base64.NO_WRAP)
            sendStatus(0, Bundle().apply { putString("art_chunk", "${file.name}:$encoded") })
        }
    }

    private fun drive(seconds: Int, x: Float, y: Float, amplitude: Float, gyro: Boolean): Int {
        val start = SystemClock.uptimeMillis()
        val end = start + seconds * 1_000L
        var frames = 0
        var due = start
        var down = 0L
        fun inject(action: Int, offset: Float = 0f) {
            val event = MotionEvent.obtain(down, SystemClock.uptimeMillis(), action,
                if (gyro) x else x + offset, if (gyro) y - offset.coerceAtLeast(0f) else y, 0)
            event.source = InputDevice.SOURCE_TOUCHSCREEN
            try { sendPointerSync(event) } finally { event.recycle() }
            frames++
        }
        try {
            while (SystemClock.uptimeMillis() < end) {
                val at = SystemClock.uptimeMillis()
                if (down == 0L || at - down >= 4_000L) {
                    if (down != 0L) inject(MotionEvent.ACTION_UP)
                    down = SystemClock.uptimeMillis()
                    inject(MotionEvent.ACTION_DOWN)
                } else {
                    inject(MotionEvent.ACTION_MOVE, amplitude * sin((at - down) * .004).toFloat())
                }
                due = maxOf(due + 33, SystemClock.uptimeMillis())
                SystemClock.sleep((due - SystemClock.uptimeMillis()).coerceAtLeast(0))
            }
        } finally {
            if (down != 0L) inject(MotionEvent.ACTION_UP)
        }
        return frames
    }

    private fun findView(view: View, predicate: (View) -> Boolean): View? {
        if (predicate(view)) return view
        if (view is ViewGroup) for (index in 0 until view.childCount) {
            findView(view.getChildAt(index), predicate)?.let { return it }
        }
        return null
    }

    private fun await(label: String, ready: () -> Boolean) {
        val deadline = SystemClock.uptimeMillis() + 20_000
        while (SystemClock.uptimeMillis() < deadline) {
            if (ready()) return
            SystemClock.sleep(50)
        }
        error("$label timed out")
    }
}
