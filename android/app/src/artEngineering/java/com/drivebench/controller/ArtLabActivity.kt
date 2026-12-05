package com.drivebench.controller

import android.app.Activity
import android.os.Bundle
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

    private companion object { const val TAG = "DriveBenchArtTrial" }
}
