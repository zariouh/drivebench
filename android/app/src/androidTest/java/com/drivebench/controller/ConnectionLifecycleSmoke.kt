package com.drivebench.controller

import android.app.Activity
import android.app.ActivityManager
import android.app.Instrumentation
import android.app.Application
import android.app.KeyguardManager
import android.content.Intent
import android.os.Bundle
import android.os.Build
import android.os.ParcelFileDescriptor
import android.os.PowerManager
import android.os.SystemClock
import android.view.KeyEvent
import android.view.View
import android.view.ViewGroup

/** Run on a test device using a fresh QR from a reachable Receiver with ready output. */
open class ConnectionLifecycleSmoke : Instrumentation() {
    private lateinit var args: Bundle
    private var observedLink: PhoneLink? = null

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
        var cockpit = launchFocusedCockpit(gyro = false).first
        val link = PhoneConnection.link(targetContext)
        observedLink = link
        check(!link.connectionActive) { "Start with DriveBench disconnected" }
        val invitation = PairInfo.parse(pairing)
        val usb = invitation.transport == ConnectionTransport.USB
        val reuseSavedTrust = args.getString("reuse_saved_trust") == "true"
        val otherTransport = if (usb) ConnectionTransport.WIFI else ConnectionTransport.USB
        val priorTrust = PairingVault(targetContext).load().firstOrNull { it.pin == invitation.pin }
        if (reuseSavedTrust) check(priorTrust?.endpoint(otherTransport) != null) {
            "First pair this Receiver using its other connection type"
        }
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
        if (args.getString("wifi_stability") == "true") {
            val report = link.connectionReport()
            check("Active local Wi-Fi request acquired" in report && "Active local Wi-Fi request released" in report) {
                "Failed TLS pairing did not acquire and retire its scoped Wi-Fi request"
            }
        }
        val failedTls = checkNotNull(link.connectionExport().lastPairingFailure)
        check(failedTls.exceptionTypes.isNotEmpty())

        pairThroughDirectory(cockpit, pairing)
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
        if (args.getString("wifi_stability") == "true") {
            check(!usb)
            verifyLocalWifi(cockpit, invitation, savedTrust, link, session)
            return
        }
        val hadFrameworkLock = link.connectionReport().lineSequence().lastOrNull { "held=" in it }?.endsWith("held=true") == true
        if (args.getString("network_fixture") == "emulator") {
            check(link.supportsGameButton) { "The Receiver did not negotiate Start/Menu" }
            await("Start/Menu readiness in the cockpit") {
                var pressed = false
                runOnMainSync {
                    val label = targetContext.getString(R.string.cockpit_game_button)
                    pressed = findAction(cockpit.window.decorView, label)?.let { it.isEnabled && it.performClick() } == true
                }
                pressed
            }
            // Leave the session interactive for the negotiated pulse. The peer verifies its count.
            SystemClock.sleep(150)
        }

        // Exercise the established driving-to-Home transition, independently of recovery from an input stall.
        await("Fresh active controls before Home") { freshDriving(link, session) }
        recordLifecycleBoundary("before Home", link)
        systemKey(KeyEvent.KEYCODE_HOME)
        recordLifecycleBoundary("Home command completed", link)
        await("Home releases controls without disconnecting") { sameReleasedConnection(link, session) }
        shell("am start --activity-reorder-to-front -n ${targetContext.packageName}/${MainActivity::class.java.name}")
        await("Home return activates automatically") { link.diagnosticSession == session && link.view.phase == DrivePhase.DRIVING }

        val recreated = addMonitor(MainActivity::class.java.name, null, false)
        runOnMainSync { cockpit.recreate() }
        cockpit = checkNotNull(waitForMonitorWithTimeout(recreated, 10_000) as? MainActivity) { "Activity recreation timed out" }
        await("Recreation preserves session and service") {
            link.diagnosticSession == session && link.view.phase == DrivePhase.DRIVING && serviceRunning()
        }

        await("Fresh active controls before screen-off") { freshDriving(link, session) }
        systemKey(KeyEvent.KEYCODE_SLEEP)
        recordLifecycleBoundary("screen-off key injected", link)
        try {
            await("Screen-off releases controls without disconnecting") { sameReleasedConnection(link, session) }
        } finally {
            systemKey(KeyEvent.KEYCODE_WAKEUP)
            shell("wm dismiss-keyguard")
        }
        await("Screen-on activates automatically") { link.diagnosticSession == session && link.view.phase == DrivePhase.DRIVING }

        runOnMainSync { cockpit.finishAndRemoveTask() }
        await("Task removal stops the service and transport") { !link.connectionActive && !serviceRunning() }
        check(link.canReconnect) { "Task removal lost saved pairing" }
        if (hadFrameworkLock) check(link.connectionReport().lineSequence().any {
            "released (" in it && it.endsWith("held=false")
        }) { "Task removal did not release the framework Wi-Fi request" }

        cockpit = launchFocusedCockpit(gyro = false).first
        waitForIdleSync()
        check(link.view.offlinePractice && !link.connectionActive && link.canReconnect) {
            "Reopened cockpit must be disconnected with pairing still available"
        }
        val useSavedAddress = args.getString("network_fixture") == "emulator"
        reconnectThroughDirectory(cockpit, invitation.transport, useSavedAddress)
        await("Saved PC reconnect activates a new session automatically") {
            link.diagnosticSession != session && link.view.phase == DrivePhase.DRIVING && serviceRunning()
        }
        runOnMainSync { cockpit.finishAndRemoveTask() }
        await("Second task removal retires the service and transport") { !link.connectionActive && !serviceRunning() }
        if (args.getString("network_fixture") == "emulator") {
            cockpit = launchFocusedCockpit(gyro = false).first
            reconnectThroughDirectory(cockpit, invitation.transport, useSavedAddress = true)
            await("Reconnect before Wi-Fi interruption") { link.view.phase == DrivePhase.DRIVING && serviceRunning() }
            try {
                shell("svc wifi disable")
                await("Wi-Fi removal retires the service and releases controls") { !link.connectionActive && !serviceRunning() }
                check(PairingVault(targetContext).load().single { it.pin == invitation.pin } == savedTrust)
            } finally {
                shell("svc wifi enable")
            }
            runOnMainSync { cockpit.finishAndRemoveTask() }
        }
    }

    private fun verifyLocalWifi(
        cockpit: MainActivity, invitation: PairInfo, saved: SavedPairing, link: PhoneLink, session: Long
    ) {
        val acquired = "Active local Wi-Fi request acquired"
        val released = "Active local Wi-Fi request released"
        await("Both Wi-Fi callbacks agree on the selected network") {
            val report = link.connectionReport()
            acquired in report && "Active Wi-Fi request satisfied · selected=true" in report
        }
        await("Fresh active controls before Home") { freshDriving(link, session) }
        systemKey(KeyEvent.KEYCODE_HOME)
        await("Background keeps selected Wi-Fi and the active request") {
            sameReleasedConnection(link, session) &&
                link.connectionReport().lastIndexOf(acquired) > link.connectionReport().lastIndexOf(released)
        }
        shell("am start --activity-reorder-to-front -n ${targetContext.packageName}/${MainActivity::class.java.name}")
        await("Foreground resumes automatic activation") {
            link.diagnosticSession == session && link.view.phase == DrivePhase.DRIVING
        }
        runOnMainSync { link.disconnectAfterRelease() }
        await("Explicit disconnect releases the active network request") {
            !link.connectionActive && !serviceRunning() &&
                link.connectionReport().lastIndexOf(released) > link.connectionReport().lastIndexOf(acquired)
        }
        runOnMainSync { cockpit.finishAndRemoveTask() }
        val reopened = launchFocusedCockpit(gyro = false).first
        reconnectThroughDirectory(reopened, invitation.transport, useSavedAddress = true)
        await("Saved Wi-Fi reconnect acquires a fresh request and activates") {
            link.diagnosticSession != session && link.view.phase == DrivePhase.DRIVING && serviceRunning() &&
                link.connectionReport().lastIndexOf(acquired) > link.connectionReport().lastIndexOf(released)
        }
        try {
            shell("svc wifi disable")
            await("Loss of selected Wi-Fi releases the request and retires controls") {
                !link.connectionActive && !serviceRunning() &&
                    link.connectionReport().lastIndexOf(released) > link.connectionReport().lastIndexOf(acquired)
            }
            check(PairingVault(targetContext).load().single { it.pin == invitation.pin } == saved)
        } finally {
            shell("svc wifi enable")
            runOnMainSync { reopened.finishAndRemoveTask() }
        }
    }

    private fun pairThroughDirectory(cockpit: MainActivity, pairing: String) {
        click(cockpit, targetContext.getString(R.string.cockpit_connect))
        click(cockpit, "Pair new PC")
        click(cockpit, "Paste pairing code instead")
        runOnMainSync {
            val field = findView(cockpit.window.decorView) { it is android.widget.EditText } as? android.widget.EditText
            checkNotNull(field) { "Pairing code field missing" }.setText(pairing)
        }
        click(cockpit, "Connect securely")
        click(cockpit, "Close connection hub")
    }

    private fun reconnectThroughDirectory(cockpit: MainActivity, transport: ConnectionTransport, useSavedAddress: Boolean) {
        click(cockpit, targetContext.getString(R.string.cockpit_connect))
        val evidence = if (transport == ConnectionTransport.USB) "Verified" else "Discovered"
        var manual = false
        await("Saved computer row for ${transport.label}") {
            var tapped = false
            runOnMainSync {
                check(findView(cockpit.window.decorView) { (it as? android.widget.TextView)?.text?.startsWith("Connection: ") == true } == null)
                val row = findView(cockpit.window.decorView) {
                    val description = it.contentDescription?.toString().orEmpty()
                    description.endsWith(", ${transport.label}, $evidence") ||
                        useSavedAddress && description.endsWith(", Saved · not verified")
                }
                if (row?.isEnabled == true) {
                    manual = row.contentDescription.toString().endsWith(", Saved · not verified")
                    tapped = row.performClick()
                }
            }
            tapped
        }
        if (manual) click(cockpit, "Try saved ${transport.label}")
        // As in normal use, close Connect so the input owner can provide fresh neutral.
        click(cockpit, "Close connection hub")
    }

    private fun click(cockpit: MainActivity, label: String) = await("$label button") {
        var tapped = false
        runOnMainSync {
            val button = findView(cockpit.window.decorView) {
                it.isShown && it.isEnabled && it.isClickable &&
                    (it.contentDescription == label || (it as? android.widget.TextView)?.text == label)
            }
            tapped = button?.performClick() == true
        }
        tapped
    }

    private fun findView(view: View, predicate: (View) -> Boolean): View? {
        if (predicate(view)) return view
        if (view is ViewGroup) for (index in 0 until view.childCount)
            findView(view.getChildAt(index), predicate)?.let { return it }
        return null
    }

    private fun findAction(view: View, label: String): View? {
        if (view.contentDescription == label) return view
        if (view is ViewGroup) for (index in 0 until view.childCount)
            findAction(view.getChildAt(index), label)?.let { return it }
        return null
    }

    @Suppress("DEPRECATION") // Android exposes the calling app's own services on API 26+.
    private fun serviceRunning() =
        targetContext.getSystemService(ActivityManager::class.java).getRunningServices(Int.MAX_VALUE)
            .any { it.service.className == PhoneConnectionService::class.java.name && it.foreground }

    private fun sameReleasedConnection(link: PhoneLink, session: Long) =
        link.diagnosticSession == session && link.view.phase == DrivePhase.PAUSED && link.view.releaseConfirmed && serviceRunning()

    private fun freshDriving(link: PhoneLink, session: Long): Boolean {
        val state = link.view
        val snapshot = link.snapshot
        val now = SystemClock.elapsedRealtimeNanos() / 1_000
        return link.diagnosticSession == session && state.phase == DrivePhase.DRIVING &&
            state.epoch == snapshot.recoveryEpoch && state.armGeneration == snapshot.armGeneration &&
            SenderHealth.interruption(snapshot, now, 0) == null
    }

    private fun recordLifecycleBoundary(boundary: String, link: PhoneLink) {
        val state = link.view
        val input = link.snapshot
        val age = (SystemClock.elapsedRealtimeNanos() / 1_000 - input.producedUs).takeIf { input.producedUs > 0 }
        sendStatus(0, Bundle().apply {
            putString("stream", "\nlifecycle $boundary: stage=${state.stage} phase=${state.phase} " +
                "generation=${state.armGeneration}/${input.armGeneration} epoch=${state.epoch}/${input.recoveryEpoch} " +
                "snapshot_age_us=$age disabled=${input.disabledReason}\n")
        })
    }

    private fun shell(command: String) { shellOutput(command) }

    private fun systemKey(code: Int) {
        val down = SystemClock.uptimeMillis()
        check(uiAutomation.injectInputEvent(KeyEvent(down, down, KeyEvent.ACTION_DOWN, code, 0), false))
        check(uiAutomation.injectInputEvent(KeyEvent(down, SystemClock.uptimeMillis(), KeyEvent.ACTION_UP, code, 0), false))
    }

    private fun shellOutput(command: String): String = ParcelFileDescriptor.AutoCloseInputStream(
        uiAutomation.executeShellCommand(command)
    ).bufferedReader().use { it.readText() }

    protected fun launchFocusedCockpit(gyro: Boolean): Pair<MainActivity, Long> {
        val application = targetContext.applicationContext as Application
        val activities = CockpitActivityTracker()
        application.registerActivityLifecycleCallbacks(activities)
        runOnMainSync { PhoneConnection.mode = if (gyro) DrivingMode.GYRO else DrivingMode.TOUCH }
        val beforeLaunch = SystemClock.elapsedRealtimeNanos()
        startActivitySync(Intent(targetContext, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        val launched = SystemClock.elapsedRealtimeNanos()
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
        return checkNotNull(focusedCockpit) to (launched-beforeLaunch) / 1_000_000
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


    private fun await(label: String, done: () -> Boolean) {
        val deadline = SystemClock.uptimeMillis() + 15_000
        while (SystemClock.uptimeMillis() < deadline) {
            if (done()) return
            SystemClock.sleep(50)
        }
        val link = observedLink
        val status = link?.cockpitConnection()
        error("$label timed out (stage=${status?.view?.stage}, phase=${status?.view?.phase}, " +
            "reason=${status?.view?.reason}, preparation=${status?.activationBlock()}, service=${serviceRunning()})")
    }
}
