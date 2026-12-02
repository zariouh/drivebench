package com.drivebench.controller

import android.app.Activity
import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Process
import android.os.SystemClock
import android.widget.Toast
import androidx.core.content.FileProvider
import java.io.File
import java.io.OutputStreamWriter
import java.time.Instant
import java.util.UUID
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

class DiagnosticFileProvider : FileProvider()

internal object AndroidFlight {
    val recorder by lazy { FlightRecorder() }
    fun now() = SystemClock.elapsedRealtimeNanos() / 1000
    private val anchorUs = now()
    private val anchorUtc = Instant.now().toString()
    private val archive by lazy { FlightArchive(recorder, BuildConfig.VERSION_NAME, UUID.randomUUID().toString(),
        anchorUs, anchorUtc, Build.VERSION.SDK_INT, Process.myPid(), BuildConfig.SOURCE_REVISION) }
    private val worker = Executors.newSingleThreadScheduledExecutor { job ->
        Thread(job, "DriveBenchDiagnostics").apply { isDaemon = true; priority = Thread.MIN_PRIORITY }
    }
    private val started = AtomicBoolean()
    private val exporting = AtomicBoolean()
    private val pauseSavePending = AtomicBoolean()
    private lateinit var history: File
    private var exportSlot = 0
    private var lastSave = 0L
    private var savedIncidents = 0L
    private var followup = false
    val hud: HudTransitionRecorder = HudTransitionRecorder { order ->
        worker.schedule({ preserveHud(order) }, 1, TimeUnit.SECONDS)
    }

    private fun preserveHud(order: Long) = hud.preserve(order)

    private fun writeHud(zip: ZipOutputStream) {
        zip.putNextEntry(ZipEntry("hud-transitions.csv"))
        val writer = OutputStreamWriter(zip, Charsets.UTF_8).buffered()
        hud.write(writer)
        writer.flush()
        zip.closeEntry()
    }

    fun start(context: Context) {
        if (!started.compareAndSet(false, true)) return
        history = File(context.filesDir, "flight")
        worker.execute {
            try {
                history.mkdirs()
                val current = File(history, "current.zip")
                if (current.isFile) current.renameTo(File(history, "previous.zip"))
            } catch (_: SecurityException) { }
        }
        worker.scheduleWithFixedDelay({ checkpoint() }, 2, 2, TimeUnit.SECONDS)
    }
    private fun save(path: File, limit: Int, includeHistory: Boolean = false, connection: ConnectionExport? = null) {
        path.parentFile?.mkdirs()
        val temporary = File(path.parentFile, path.name + ".tmp")
        try {
            temporary.outputStream().buffered().use {
                if (BuildConfig.FLIGHT_RECORDER) {
                    archive.write(it, limit, File(history, "previous.zip").takeIf { includeHistory },
                        File(history, "incident.zip").takeIf { includeHistory },
                        connection = connection, extra = if (BuildConfig.HUD_RECORDER && includeHistory) ::writeHud else null)
                } else {
                    val manifest = """{"schema":1,"component":"android-hud","build":"${BuildConfig.VERSION_NAME}"${sourceRevisionField(BuildConfig.SOURCE_REVISION)},"clock":"android-elapsed-realtime-us","anchor_us":$anchorUs,"anchor_utc":"$anchorUtc"}"""
                    writeHudArchive(it, manifest, connection, ::writeHud)
                }
            }
            if (!temporary.renameTo(path)) throw java.io.IOException("Could not commit diagnostics ZIP")
        } finally { temporary.delete() }
    }
    private fun checkpoint(force: Boolean = false) {
        val time = now()
        val count = recorder.incidentCount.get()
        val newIncident = count != savedIncidents
        if (!force && time - lastSave < (if (newIncident || followup) 6_000_000 else 30_000_000)) return
        try {
            save(File(history, "current.zip"), 3072)
            if (newIncident || followup) save(File(history, "incident.zip"), 8192)
            followup = newIncident
            savedIncidents = count
            lastSave = time
        } catch (_: java.io.IOException) { lastSave = time }
          catch (_: SecurityException) { lastSave = time }
    }
    fun persistOnPause() {
        if (started.get() && pauseSavePending.compareAndSet(false, true))
            worker.execute {
                try { checkpoint(force = true) }
                finally { pauseSavePending.set(false) }
            }
    }
    internal fun saveExport(path: File, connection: ConnectionExport) =
        save(path, if (BuildConfig.FLIGHT_RECORDER) recorder.events.capacity else 0, includeHistory = true, connection = connection)

    fun share(activity: Activity, connection: ConnectionExport) {
        if (!exporting.compareAndSet(false, true)) return
        val cache = activity.cacheDir
        worker.execute {
            val path = File(cache, "flight-exports/DriveBench-Android-${exportSlot++ and 1}.zip")
            val uri = try {
                saveExport(path, connection)
                FileProvider.getUriForFile(activity, activity.packageName + ".diagnostics", path)
            } catch (_: Exception) { null }
            activity.runOnUiThread {
                exporting.set(false)
                if (activity.isFinishing || activity.isDestroyed) return@runOnUiThread
                if (uri == null) Toast.makeText(activity, "Could not export diagnostics", Toast.LENGTH_SHORT).show()
                else {
                    val intent = Intent(Intent.ACTION_SEND).apply {
                        type = "application/zip"
                        putExtra(Intent.EXTRA_STREAM, uri)
                        clipData = ClipData.newRawUri("DriveBench diagnostics", uri)
                        addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                    }
                    activity.startActivity(Intent.createChooser(intent, "Export Diagnostics"))
                }
            }
        }
    }
}
