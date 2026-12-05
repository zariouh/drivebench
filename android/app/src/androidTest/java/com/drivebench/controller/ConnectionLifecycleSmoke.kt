package com.drivebench.controller

import android.app.Activity
import android.app.ActivityManager
import android.app.Instrumentation
import android.content.Intent
import android.os.Bundle
import android.os.Build
import android.os.ParcelFileDescriptor
import android.os.SystemClock

/** Run on a test device using a fresh QR from a reachable Receiver with ready output. */
open class ConnectionLifecycleSmoke : Instrumentation() {
    private lateinit var args: Bundle

    override fun onCreate(arguments: Bundle) {
        super.onCreate(arguments)
        args = arguments
        start()
    }

    override fun onStart() {
        try {
            exercise(checkNotNull(args.getString("pairing")) { "Supply a fresh pairing URI for the test Receiver" })
            finish(Activity.RESULT_OK, Bundle().apply { putString("stream", "\nPASS DriveBench runtime connection lifecycle\n") })
        } catch (failure: Exception) {
            finish(Activity.RESULT_CANCELED, Bundle().apply {
                putString("stream", "\nFAIL DriveBench runtime connection lifecycle: ${failure.javaClass.simpleName}: ${failure.message}\n")
            })
        }
    }

    private fun exercise(pairing: String) {
        if (Build.VERSION.SDK_INT >= 33)
            shell("pm grant ${targetContext.packageName} android.permission.POST_NOTIFICATIONS")
        val intent = Intent(targetContext, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        var cockpit = startActivitySync(intent) as MainActivity
        val link = PhoneConnection.link(targetContext)
        check(!link.connectionActive) { "Start with DriveBench disconnected" }
        val invitation = PairInfo.parse(pairing)
        val usb = invitation.transport == ConnectionTransport.USB
        val reuseSavedTrust = args.getString("reuse_saved_trust") == "true"
        val otherTransport = if (usb) ConnectionTransport.WIFI else ConnectionTransport.USB
        val priorTrust = PairingVault(targetContext).load().firstOrNull { it.pin == invitation.pin }
        if (reuseSavedTrust) check(priorTrust?.endpoint(otherTransport) != null) {
            "First pair this Receiver using its other connection type"
        }
        link.selectTransport(invitation.transport)
        val wifiBeforePairing = link.connectionExport().wifiRequest
        // A deliberate invalid paste exercises the Activity -> PhoneLink -> real shared ZIP path before TLS exists.
        runOnMainSync { cockpit.pair("private-invalid-invitation") }
        val export = java.io.File.createTempFile("pairing-check", ".zip", targetContext.cacheDir)
        try {
            AndroidFlight.saveExport(export, link.connectionExport())
            java.util.zip.ZipFile(export).use { zip ->
                val report = zip.getInputStream(checkNotNull(zip.getEntry("connection.txt"))).bufferedReader().use { it.readText() }
                check("stage=INVITATION" in report && "private-invalid-invitation" !in report)
            }
        } finally { export.delete() }
        val invalidAddress = pairing.replace(Regex("(?<=host=)[^&]+"), "2001:db8::1")
        check(invalidAddress != pairing)
        runOnMainSync { cockpit.pair(invalidAddress) }
        check(link.connectionExport().lastPairingFailure?.step == ConnectionStep.ENDPOINT_VALIDATION)
        check(!link.connectionActive)
        // A mismatched test pin fails before the phone sends the real invitation token.
        val pin = invitation.pin
        val wrongPin = (if (pin.first() == '0') "1" else "0") + pin.drop(1)
        val untrusted = pairing.replace(Regex("(?i)(?<=pin=)[0-9a-f]{64}"), wrongPin)
        check(untrusted != pairing)
        runOnMainSync { cockpit.pair(untrusted) }
        await("Failed TLS pairing retires its service and preserves its failure") {
            !link.connectionActive && !serviceRunning() &&
                link.connectionExport().lastPairingFailure?.step == ConnectionStep.TLS_HANDSHAKE
        }
        val failedTls = checkNotNull(link.connectionExport().lastPairingFailure)
        check(failedTls.exceptionTypes.isNotEmpty())

        runOnMainSync { cockpit.pair(pairing) }
        await("Automatic activation after secure pairing and fresh UDP feedback") {
            link.view.phase == DrivePhase.DRIVING && serviceRunning()
        }
        check(link.connectionExport().lastPairingFailure == failedTls)
        val savedTrust = PairingVault(targetContext).load().single { it.pin == invitation.pin }
        check(savedTrust.endpoint(invitation.transport) == invitation.endpoint)
        if (priorTrust != null) {
            check(savedTrust.credential == priorTrust.credential && savedTrust.device == priorTrust.device)
            check(savedTrust.endpoint(otherTransport) == priorTrust.endpoint(otherTransport))
        }
        if (usb) {
            val report = link.connectionExport()
            check("TCP and UDP pinned; Receiver confirmed USB" in report.transportReport)
            check(report.wifiRequest == wifiBeforePairing) { "USB must never request a Wi-Fi lock" }
        }
        val session = link.diagnosticSession
        val hadFrameworkLock = link.connectionReport().lineSequence().lastOrNull { "held=" in it }?.endsWith("held=true") == true

        shell("input keyevent KEYCODE_HOME")
        await("Home releases controls without disconnecting") { sameReleasedConnection(link, session) }
        shell("am start --activity-reorder-to-front -n ${targetContext.packageName}/${MainActivity::class.java.name}")
        await("Home return activates automatically") { link.diagnosticSession == session && link.view.phase == DrivePhase.DRIVING }

        val recreated = addMonitor(MainActivity::class.java.name, null, false)
        runOnMainSync { cockpit.recreate() }
        cockpit = checkNotNull(waitForMonitorWithTimeout(recreated, 10_000) as? MainActivity) { "Activity recreation timed out" }
        await("Recreation preserves session and service") {
            link.diagnosticSession == session && link.view.phase == DrivePhase.DRIVING && serviceRunning()
        }

        shell("input keyevent KEYCODE_SLEEP")
        try {
            await("Screen-off releases controls without disconnecting") { sameReleasedConnection(link, session) }
        } finally {
            shell("input keyevent KEYCODE_WAKEUP")
            shell("wm dismiss-keyguard")
        }
        await("Screen-on activates automatically") { link.diagnosticSession == session && link.view.phase == DrivePhase.DRIVING }

        runOnMainSync { cockpit.finishAndRemoveTask() }
        await("Task removal stops the service and transport") { !link.connectionActive && !serviceRunning() }
        check(link.canReconnect) { "Task removal lost saved pairing" }
        if (hadFrameworkLock) check(link.connectionReport().lineSequence().any {
            "released (" in it && it.endsWith("held=false")
        }) { "Task removal did not release the framework Wi-Fi request" }

        cockpit = startActivitySync(intent) as MainActivity
        waitForIdleSync()
        check(link.view.offlinePractice && !link.connectionActive && link.canReconnect) {
            "Reopened cockpit must be disconnected with pairing still available"
        }
        runOnMainSync { cockpit.reconnectSavedPc() }
        await("Saved PC reconnect activates a new session automatically") {
            link.diagnosticSession != session && link.view.phase == DrivePhase.DRIVING && serviceRunning()
        }
        runOnMainSync { cockpit.finishAndRemoveTask() }
        await("Second task removal retires the service and transport") { !link.connectionActive && !serviceRunning() }
    }

    @Suppress("DEPRECATION") // Android exposes the calling app's own services on API 26+.
    private fun serviceRunning() =
        targetContext.getSystemService(ActivityManager::class.java).getRunningServices(Int.MAX_VALUE)
            .any { it.service.className == PhoneConnectionService::class.java.name && it.foreground }

    private fun sameReleasedConnection(link: PhoneLink, session: Long) =
        link.diagnosticSession == session && link.view.phase == DrivePhase.PAUSED && link.view.releaseConfirmed && serviceRunning()

    private fun shell(command: String) {
        ParcelFileDescriptor.AutoCloseInputStream(uiAutomation.executeShellCommand(command)).use { it.readBytes() }
    }

    private fun await(label: String, done: () -> Boolean) {
        val deadline = SystemClock.uptimeMillis() + 15_000
        while (SystemClock.uptimeMillis() < deadline) {
            if (done()) return
            SystemClock.sleep(50)
        }
        error("$label timed out")
    }
}
