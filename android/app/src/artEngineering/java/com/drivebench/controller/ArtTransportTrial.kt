package com.drivebench.controller

import android.content.Context
import android.os.Debug
import android.os.Process
import android.os.SystemClock
import java.io.File
import kotlin.math.sin

/** Exercises the actual transport with a synthetic, test-owned input publisher. */
internal object ArtTransportTrial {
    fun run(context: Context, directory: File, pairing: String, seconds: Int, main: (() -> Unit) -> Unit): LinkView {
        require(seconds in 20..1800)
        val latency = AndroidLatencyTrace()
        val trace = ArtLabTrace()
        val link = PhoneLink(context, latency)
        val owner = Any()
        val invitation = link.parseInvitation(pairing)
        require(invitation.endpoint.host == "10.0.2.2")
        val launch = SystemClock.elapsedRealtimeNanos()
        main {
            link.attachUi(owner) {}
            link.setInteractive(owner, true)
            link.selectTransport(invitation.transport)
            link.connectInvitation(invitation)
        }
        var samples = 0L
        var endView: LinkView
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
            endView = link.view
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
        } finally {
            main {
                link.detachUi(owner)
                link.disconnect()
            }
        }
        check(!link.connectionActive) { "Transport did not retire" }
        return endView
    }
}
