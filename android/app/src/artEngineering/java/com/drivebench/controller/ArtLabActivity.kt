package com.drivebench.controller

import android.app.Activity
import android.app.Application
import android.content.Intent
import android.os.Bundle
import android.os.SystemClock
import android.util.Base64
import android.util.Log
import android.view.WindowManager
import android.widget.TextView
import java.io.File
import java.util.concurrent.FutureTask
import java.util.concurrent.TimeUnit

/** Launches the ART component control with the ordinary application class loader. */
class ArtLabActivity : Activity() {
    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        check(BuildConfig.ART_ENGINEERING && BuildConfig.MINIMAL_DIAGNOSTICS)
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        setContentView(TextView(this).apply { text = "DriveBench ART engineering workload" })
        if (state != null) return
        val seconds = intent.getIntExtra("seconds", 120)
        val invitation = intent.getStringExtra("pairing")
        val cockpitMode = intent.getStringExtra("cockpit")
        if (cockpitMode != null && invitation != null) {
            trainCockpit(invitation, if (cockpitMode == "gyro") DrivingMode.GYRO else DrivingMode.TOUCH, seconds)
            return
        }
        val directory = File(filesDir, "art-standalone").apply { mkdirs() }
        Thread({
            try {
                val endView = if (invitation == null) {
                    ArtComponentTrial.run(directory, seconds, false)
                    null
                } else {
                    ArtTransportTrial.run(applicationContext, directory, invitation, seconds) { task ->
                        val dispatch = FutureTask(Runnable { task() }, Unit)
                        runOnUiThread(dispatch)
                        dispatch.get(10, TimeUnit.SECONDS)
                    }
                }
                val files = if (invitation == null) listOf("trial.txt", "stages.csv")
                    else listOf("trial.txt", "stages.csv", "compact.csv")
                for (filename in files) {
                    File(directory, filename).inputStream().use { input ->
                        val chunk = ByteArray(1_500)
                        while (true) {
                            val count = input.read(chunk)
                            if (count < 0) break
                            Log.i(TAG, "art_chunk=$filename:${Base64.encodeToString(chunk, 0, count, Base64.NO_WRAP)}")
                        }
                    }
                }
                if (invitation == null) Log.i(TAG, "PASS Android ART component trial")
                else {
                    val status = checkNotNull(endView)
                    check(status.armed && status.phase == DrivePhase.DRIVING) {
                        "The transport ended outside driving: ${status.stage}/${status.reason}"
                    }
                    Log.i(TAG, "PASS authenticated Android ART trial")
                }
            } catch (failure: Exception) {
                Log.e(TAG, "FAIL Android ART trial: ${failure.javaClass.simpleName}: ${failure.message}")
            }
        }, "DriveBenchArtTrial").start()
    }

    private fun trainCockpit(invitation: String, mode: DrivingMode, seconds: Int) {
        val tracker = CockpitTracker()
        application.registerActivityLifecycleCallbacks(tracker)
        PhoneConnection.mode = mode
        startActivity(Intent(this, MainActivity::class.java))
        Thread({
            val link = PhoneConnection.link(applicationContext)
            try {
                var paired = false
                val deadline = SystemClock.elapsedRealtime() + 20_000
                while (SystemClock.elapsedRealtime() < deadline && link.view.phase != DrivePhase.DRIVING) {
                    val dispatch = FutureTask(Runnable {
                        val cockpit = tracker.resumed?.takeIf { it.hasWindowFocus() } ?: return@Runnable
                        if (!paired) {
                            cockpit.pair(invitation)
                            paired = true
                        } else if (mode == DrivingMode.GYRO && link.view.connected && !PhoneConnection.gyro.calibrated) {
                            val label = cockpit.getString(R.string.cockpit_recenter)
                            val matches = ArrayList<android.view.View>(1)
                            cockpit.window.decorView.findViewsWithText(matches, label, android.view.View.FIND_VIEWS_WITH_CONTENT_DESCRIPTION)
                            matches.firstOrNull { it.contentDescription == label }?.performClick()
                        }
                    }, Unit)
                    runOnUiThread(dispatch)
                    dispatch.get(5, TimeUnit.SECONDS)
                    SystemClock.sleep(100)
                }
                check(link.view.phase == DrivePhase.DRIVING) { "Cockpit did not arm: ${link.view.stage}/${link.view.reason}" }
                // The shell delivers ordinary touchscreen events to the visible Activity.
                Log.i(TAG, "Cockpit profile armed $mode")
                SystemClock.sleep(seconds * 1_000L)
                check(link.view.phase == DrivePhase.DRIVING) { "Cockpit left driving: ${link.view.stage}/${link.view.reason}" }
                Log.i(TAG, "PASS authenticated Android ART cockpit profile")
            } catch (failure: Exception) {
                Log.e(TAG, "FAIL Android ART trial: ${failure.javaClass.simpleName}: ${failure.message}")
            } finally {
                application.unregisterActivityLifecycleCallbacks(tracker)
            }
        }, "DriveBenchArtProfile").start()
    }

    private class CockpitTracker : Application.ActivityLifecycleCallbacks {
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

    private companion object { const val TAG = "DriveBenchArtTrial" }
}
