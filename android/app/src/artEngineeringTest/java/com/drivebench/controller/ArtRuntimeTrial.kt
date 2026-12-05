package com.drivebench.controller

import android.app.Activity
import android.os.Bundle
import android.os.Debug
import android.os.ParcelFileDescriptor
import android.os.Process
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
            val component = input in listOf("sender-component", "gyro-component", "gyro-offline")
            when {
                input == "gyro-offline" -> runOfflineGyroTrial()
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

    private fun runTransportTrial() {
        check(BuildConfig.ART_ENGINEERING && BuildConfig.MINIMAL_DIAGNOSTICS && BuildConfig.WIFI_LOW_LATENCY)
        val seconds = checkNotNull(args.getString("seconds")).toInt()
        val directory = File(targetContext.filesDir, "art-trial").apply { mkdirs() }
        val state = ArtTransportTrial.run(targetContext, directory, checkNotNull(args.getString("pairing")), seconds) {
            runOnMainSync(it)
        }
        for (name in listOf("compact.csv", "trial.txt", "stages.csv")) exportFile(File(directory, name))
        check(state.armed && state.phase == DrivePhase.DRIVING) {
            "The transport ended outside driving: ${state.stage}/${state.reason}"
        }
    }

    private fun runComponentTrial() {
        check(BuildConfig.ART_ENGINEERING && BuildConfig.MINIMAL_DIAGNOSTICS && BuildConfig.WIFI_LOW_LATENCY)
        val seconds = checkNotNull(args.getString("seconds")).toInt()
        val directory = File(targetContext.filesDir, "art-trial").apply { mkdirs() }
        ArtComponentTrial.run(directory, seconds, args.getString("input") == "gyro-component")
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
        val (cockpit, launchLatencyMs) = launchFocusedCockpit(gyro)
        val launched = SystemClock.elapsedRealtimeNanos()
        val link = PhoneConnection.link(targetContext)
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
                "reason=${link.view.reason}, preparation=${link.cockpitConnection().activationBlock()}, " +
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
        val pedalX = if (!gyro && args.getString("train_profile") == "true") origin[0] + geometry[0] * .75f else null
        val before = Debug.getRuntimeStats()
        val start = SystemClock.elapsedRealtimeNanos()
        val cpuStart = Process.getElapsedCpuTime()
        ArtLabTrace.active = capture
        val frames = try {
            drive(seconds, x, y, amplitude, gyro, pedalX)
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
            report.appendLine("launch_to_activity_ms=$launchLatencyMs activity_to_armed_ms=${(start-launched)/1_000_000}")
            report.appendLine("process_cpu_ms=$cpu frames_injected=$frames armed_at_end=${endView.armed} gyro=$gyro")
            report.appendLine("session_end=${endView.stage}/${endView.phase}/${endView.reason}")
            for (key in after.keys.sorted()) {
                val delta = after[key]?.toLongOrNull()?.let { value -> before[key]?.toLongOrNull()?.let(value::minus) }
                if (delta != null) report.appendLine("$key=$delta")
            }
        }
        if (args.getString("train_profile") == "true") collectRuntimeProfile(directory)
        runOnMainSync { cockpit.finishAndRemoveTask() }
        exportFile(File(directory, "compact.csv"))
        exportFile(File(directory, "trial.txt"))
        if (capture != null) exportFile(File(directory, "stages.csv"))
        if (gyro && capture != null) {
            val sensor = capture.sampleCount(ArtLabTrace.Stage.SENSOR_DELIVERY)
            val publication = capture.sampleCount(ArtLabTrace.Stage.GYRO_SAMPLE_TO_PUBLICATION)
            check(sensor > 0 && publication > 0) { "Missing authenticated gyro coverage: sensor=$sensor publication=$publication" }
        }
        check(endView.armed && endView.phase == DrivePhase.DRIVING) {
            "The measured session ended outside driving: ${endView.stage}/${endView.reason}"
        }
        await("task and transport retirement") { !link.connectionActive }
    }

    private fun runOfflineGyroTrial() {
        check(BuildConfig.ART_ENGINEERING && BuildConfig.MINIMAL_DIAGNOSTICS)
        val seconds = checkNotNull(args.getString("seconds")).toInt()
        require(seconds in 20..1800)
        val (cockpit, launchLatencyMs) = launchFocusedCockpit(true)
        val centreLabel = targetContext.getString(R.string.cockpit_recenter)
        await("a fresh virtual sensor sample usable for centering") {
            var calibrated = false
            runOnMainSync {
                if (!PhoneConnection.gyro.calibrated)
                    findView(cockpit.window.decorView) { it.contentDescription == centreLabel }?.performClick()
                calibrated = PhoneConnection.gyro.calibrated
            }
            calibrated
        }
        val trace = ArtLabTrace()
        val before = Debug.getRuntimeStats()
        val cpu = Process.getElapsedCpuTime()
        val start = SystemClock.elapsedRealtimeNanos()
        ArtLabTrace.active = trace
        try {
            SystemClock.sleep(seconds * 1_000L)
        } finally {
            ArtLabTrace.active = null
        }
        val end = SystemClock.elapsedRealtimeNanos()
        val elapsedCpu = Process.getElapsedCpuTime() - cpu
        val after = Debug.getRuntimeStats()
        val samples = trace.sampleCount(ArtLabTrace.Stage.SENSOR_DELIVERY)
        val calculations = trace.sampleCount(ArtLabTrace.Stage.GYRO_CALCULATION)
        check(samples > 0 && calculations > 0) { "Missing virtual sensor data: callbacks=$samples calculations=$calculations" }
        val directory = File(targetContext.filesDir, "art-trial").apply { mkdirs() }
        File(directory, "stages.csv").bufferedWriter().use(trace::write)
        File(directory, "trial.txt").bufferedWriter().use { report ->
            report.appendLine("source=${BuildConfig.SOURCE_REVISION} process=${Process.myPid()} start_boottime_us=${start/1000} end_boottime_us=${end/1000}")
            report.appendLine("launch_to_activity_ms=$launchLatencyMs")
            report.appendLine("process_cpu_ms=$elapsedCpu component=gyro-offline samples=$samples calculations=$calculations socket_sends=0")
            for (name in after.keys.sorted()) {
                val delta = after[name]?.toLongOrNull()?.let { value -> before[name]?.toLongOrNull()?.let(value::minus) }
                if (delta != null) report.appendLine("$name=$delta")
            }
        }
        runOnMainSync { cockpit.finishAndRemoveTask() }
        exportFile(File(directory, "trial.txt"))
        exportFile(File(directory, "stages.csv"))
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

    private fun drive(seconds: Int, x: Float, y: Float, amplitude: Float, gyro: Boolean, pedalX: Float?): Int {
        val start = SystemClock.uptimeMillis()
        val end = start + seconds * 1_000L
        var frames = 0
        var due = start
        var down = 0L
        val pointers = Array(2) { index -> MotionEvent.PointerProperties().apply {
            id = index
            toolType = MotionEvent.TOOL_TYPE_FINGER
        } }
        val positions = Array(2) { MotionEvent.PointerCoords().apply { pressure = 1f; size = .2f } }
        fun inject(action: Int, offset: Float = 0f) {
            val now = SystemClock.uptimeMillis()
            positions[0].x = if (gyro) x else x + offset
            positions[0].y = if (gyro) y - offset.coerceAtLeast(0f) else y
            positions[1].x = pedalX ?: x
            positions[1].y = y - 2 * offset.coerceAtLeast(0f)
            val pointerCount = if (pedalX == null || action == MotionEvent.ACTION_DOWN || action == MotionEvent.ACTION_UP) 1 else 2
            val batched = pedalX != null && action == MotionEvent.ACTION_MOVE
            val event = MotionEvent.obtain(down, if (batched) now - 2 else now, action, pointerCount,
                pointers, positions, 0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0)
            if (batched) event.addBatch(now, positions, 0)
            try { sendPointerSync(event) } finally { event.recycle() }
            frames++
        }
        fun release() {
            if (pedalX != null) inject(MotionEvent.ACTION_POINTER_UP or (1 shl MotionEvent.ACTION_POINTER_INDEX_SHIFT))
            inject(MotionEvent.ACTION_UP)
        }
        try {
            while (SystemClock.uptimeMillis() < end) {
                val at = SystemClock.uptimeMillis()
                if (down == 0L || at - down >= 4_000L) {
                    if (down != 0L) release()
                    down = SystemClock.uptimeMillis()
                    inject(MotionEvent.ACTION_DOWN)
                    if (pedalX != null) inject(MotionEvent.ACTION_POINTER_DOWN or (1 shl MotionEvent.ACTION_POINTER_INDEX_SHIFT))
                } else {
                    inject(MotionEvent.ACTION_MOVE, amplitude * sin((at - down) * .004).toFloat())
                }
                due = maxOf(due + 33, SystemClock.uptimeMillis())
                SystemClock.sleep((due - SystemClock.uptimeMillis()).coerceAtLeast(0))
            }
        } finally {
            if (down != 0L) release()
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
