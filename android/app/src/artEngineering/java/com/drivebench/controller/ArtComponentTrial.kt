package com.drivebench.controller

import android.os.Debug
import android.os.Process
import android.os.SystemClock
import java.io.File
import kotlin.math.sin

/** Isolated engineering workload. Prepares authenticated packet bytes without sending them. */
internal object ArtComponentTrial {
    fun run(directory: File, seconds: Int, gyroOnly: Boolean) {
        require(seconds in 20..1800)
        val component = if (gyroOnly) "gyro-component" else "sender-component"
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
            report.appendLine("process_cpu_ms=$cpu component=$component samples=$samples observed_digest=$observable socket_sends=0")
            for (name in after.keys.sorted()) {
                val delta = after[name]?.toLongOrNull()?.let { value -> before[name]?.toLongOrNull()?.let(value::minus) }
                if (delta != null) report.appendLine("$name=$delta")
            }
        }
    }
}
