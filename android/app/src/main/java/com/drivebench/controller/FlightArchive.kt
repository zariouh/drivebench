package com.drivebench.controller

import java.io.File
import java.io.OutputStream
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream

internal class FlightArchive(private val flight: FlightRecorder, private val build: String,
    private val run: String, private val anchorUs: Long, private val anchorUtc: String,
    private val sdk: Int, private val pid: Int, private val sourceRevision: String = "") {

    fun write(destination: OutputStream, limit: Int, previous: File? = null, incident: File? = null,
              connection: ConnectionExport? = null, extra: ((ZipOutputStream) -> Unit)? = null) {
        val events = flight.events.snapshot(limit)
        val incidents = flight.incidents.snapshot(256)
        ZipOutputStream(destination).use { zip ->
            zip.setLevel(1)
            text(zip, "manifest.json", """{"schema":1,"component":"android","build":"$build"${sourceRevisionField(sourceRevision)},"run":"$run","pid":$pid,"clock":"android-elapsed-realtime-us","anchor_us":$anchorUs,"anchor_utc":"$anchorUtc","sdk":$sdk,"logical_cpus":${Runtime.getRuntime().availableProcessors()},"detail":"bounded local events","detailed":true,"history_capacity":${flight.events.capacity}}""")
            text(zip, "summary.txt", "DriveBench Android $build\n${events.rows} recent events, ${flight.incidentCount.get()} incident observations.\nOrder is reservation order. Time is monotonic and local. No payloads, endpoints or secrets.")
            val counts = flight.counts().joinToString(",") {
                """{"kind":"${it.kind}","reason":"${it.reason}","count":${it.count},"first_us":${it.firstUs},"last_us":${it.lastUs}}"""
            }
            var earliest = Long.MAX_VALUE
            var latest = 0L
            for (row in 0 until events.rows) {
                val at = events.fields[row * FlightRing.WIDTH + 1]
                earliest = minOf(earliest, at); latest = maxOf(latest, at)
            }
            val duration = if (events.rows == 0) 0 else latest - earliest
            val metrics = """{"sender_gap_us":${stats(events, FlightKind.SENDER_WAKE, 8, dropZero = true)},"feedback_gap_us":${stats(events, FlightKind.FEEDBACK_VALIDATED, 10, dropZero = true)},"feedback_validation_us":${stats(events, FlightKind.FEEDBACK_VALIDATED, 8, dropZero = true)},"input_submit_us":${stats(events, FlightKind.INPUT_SEND_END, 8, dropZero = true)}}"""
            text(zip, "timing-summary.json", """{"events":${events.rows},"attempts":${flight.events.attempts.get()},"overwritten":${flight.events.overwritten.get()},"contended":${flight.events.contended.get()},"unavailable":${events.unavailable},"incident_attempts":${flight.incidents.attempts.get()},"incident_overwritten":${flight.incidents.overwritten.get()},"incident_contended":${flight.incidents.contended.get()},"incident_unavailable":${incidents.unavailable},"duration_us":$duration,"incident_counts":[$counts],"local_metrics":$metrics}""")
            rows(zip, "events.jsonl", events)
            rows(zip, "incidents.jsonl", incidents, incident = true)
            attach(zip, "previous-run.zip", previous)
            attach(zip, "recent-incident.zip", incident)
            extra?.invoke(zip)
            connection?.write(zip)
        }
    }
    private fun text(zip: ZipOutputStream, name: String, value: String) {
        zip.putNextEntry(ZipEntry(name))
        zip.write(value.toByteArray(Charsets.UTF_8))
        zip.closeEntry()
    }
    private fun stats(snapshot: FlightRing.Snapshot, kind: FlightKind, offset: Int, dropZero: Boolean): String {
        val values = LongArray(snapshot.rows)
        var count = 0
        for (row in 0 until snapshot.rows) {
            val i = row * FlightRing.WIDTH
            val value = snapshot.fields[i + offset]
            if (snapshot.fields[i + 2] == kind.ordinal.toLong() && (!dropZero || value > 0)) values[count++] = value
        }
        java.util.Arrays.sort(values, 0, count)
        fun at(q: Double): Long? = if (count == 0) null else values[kotlin.math.ceil(q * count).toInt() - 1]
        return """{"count":$count,"p50":${at(.5)},"p95":${at(.95)},"p99":${at(.99)},"max":${at(1.0)}}"""
    }
    private fun rows(zip: ZipOutputStream, name: String, snapshot: FlightRing.Snapshot, incident: Boolean = false) {
        zip.putNextEntry(ZipEntry(name))
        val f = snapshot.fields
        for (row in 0 until snapshot.rows) {
            val i = row * FlightRing.WIDTH
            val kind = FlightKind.entries[f[i + 2].toInt()]
            val reason = FlightReason.entries[f[i + 3].toInt()]
            val line = """{"order":${f[i]},"time_us":${f[i+1]},"kind":"$kind","reason":"$reason","session":"${f[i+4]}","epoch":${f[i+5]},"input_seq":"${f[i+6]}","feedback_seq":"${f[i+7]}","a":${f[i+8]},"b":${f[i+9]},"c":${f[i+10]},"d":${f[i+11]},"flags":${f[i+12]}}"""
            val encoded = if (incident) line.dropLast(1) + ""","incident_id":${f[i]},"severity":"warning"}""" else line
            zip.write(encoded.toByteArray(Charsets.UTF_8))
            zip.write(10)
        }
        zip.closeEntry()
    }
    private fun attach(zip: ZipOutputStream, name: String, file: File?) {
        if (file == null || !file.isFile || file.length() > 16L * 1024 * 1024) return
        file.inputStream().buffered().use {
            zip.putNextEntry(ZipEntry(name))
            it.copyTo(zip)
            zip.closeEntry()
        }
    }
}

internal fun sourceRevisionField(revision: String): String =
    if (revision.matches(Regex("[0-9a-f]{40}"))) ""","source_revision":"$revision"""" else ""

internal fun writeHudArchive(destination: OutputStream, manifest: String, connection: ConnectionExport?,
                             writeHud: (ZipOutputStream) -> Unit) {
    ZipOutputStream(destination).use { zip ->
        zip.putNextEntry(ZipEntry("manifest.json"))
        zip.write(manifest.toByteArray(Charsets.UTF_8))
        zip.closeEntry()
        writeHud(zip)
        connection?.write(zip)
    }
}

/** Snapshot taken when the user requests a ZIP, independent of whether a traffic session exists. */
internal data class ConnectionExport(val lastPairingFailure: PairingFailure?, val wifiRequest: String,
                                     val transportReport: String = "") {
    fun write(zip: ZipOutputStream) {
        val text = buildString {
            appendLine("Most recent failed pairing or reconnect in this Android process")
            if (lastPairingFailure == null) appendLine("None recorded")
            else with(lastPairingFailure) {
                appendLine("elapsed_us=$elapsedUs stage=${step.name} outcome=${outcome.name}")
                if (exceptionTypes.isNotEmpty()) appendLine("exception_chain=${exceptionTypes.joinToString(" -> ")}")
                if (socketCode != null) appendLine("socket_code=$socketCode")
            }
            appendLine()
            appendLine(transportReport)
            appendLine(wifiRequest)
        }
        zip.putNextEntry(ZipEntry("connection.txt"))
        zip.write(text.toByteArray(Charsets.UTF_8))
        zip.closeEntry()
    }
}
