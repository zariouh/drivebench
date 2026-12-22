package com.drivebench.controller

import java.io.Writer
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicIntegerArray
import kotlin.math.roundToInt

// Fixed primitive slots. Export may race a final callback. Never read an uncommitted row.
internal class PrecisionTrace(capacity: Int = 49152) {
    private class Lane(val width: Int, capacity: Int) {
        val data = LongArray(width * capacity)
        val ready = AtomicIntegerArray(capacity)
        val count = AtomicInteger()
        fun write(out: Writer, name: String) {
            val total = count.get()
            var saved = 0
            for (i in 0 until minOf(total, ready.length())) {
                if (ready.get(i) == 0) continue
                out.write(name)
                for (j in 0 until width) out.write(",${data[i * width + j]}")
                out.write("\n")
                saved++
            }
            out.write("db11-coverage,$name,$total,$saved\n")
        }
    }
    private val pubs = Lane(15, capacity)
    private val sends = Lane(10, capacity)
    private val pacing = Lane(7, capacity)
    private val cpu = Lane(4, (capacity + 255) / 256)
    private var callback = 0L
    private var raw = 0L
    private var low = 0L
    private var high = 0L
    private var quantum = 0L
    private var history = 0
    private var owner: Thread? = null

    fun begin(entry: Long, event: Long, minOffset: Long, maxOffset: Long, resolution: Long, batched: Int) {
        callback = entry
        raw = event
        low = minOffset
        high = maxOffset
        quantum = resolution
        history = batched
        owner = Thread.currentThread()
    }
    fun end() { owner = null }

    private var createdId = -1L
    private var startUs = 0L
    private var endUs = 0L
    fun created(id: Long, start: Long, end: Long) {
        createdId = id
        startUs = start
        endUs = end
    }

    fun publication(p: PhoneSnapshot, before: Long, after: Long) {
        val i = pubs.count.getAndIncrement()
        if (i >= pubs.ready.length()) return
        var j = i * pubs.width
        val d = pubs.data
        d[j++] = p.publicationId
        d[j++] = p.producedUs
        d[j++] = before
        d[j++] = after
        val c = p.controls
        d[j++] = quantize(c.steering, 32767)
        d[j++] = quantize(c.brake, 65535)
        d[j++] = quantize(c.throttle, 65535)
        if (owner === Thread.currentThread()) {
            d[j++] = callback
            d[j++] = raw
            d[j++] = low
            d[j++] = high
            d[j++] = quantum
            d[j] = history.toLong()
        }
        if (p.publicationId == createdId) {
            d[i * pubs.width + 13] = startUs
            d[i * pubs.width + 14] = endUs
        }
        pubs.ready.set(i, 1)
    }
    private fun quantize(x: Float, max: Int) = if (!x.isFinite()) 0L else
        (x.coerceIn(if (max == 32767) -1f else 0f, 1f) * max).roundToInt().toLong()

    fun send(session: Long, sequence: Long, p: PhoneSnapshot, selected: Long, start: Long,
             encoded: Long, call: Long, returned: Long, beforeRead: Long) {
        val i = sends.count.getAndIncrement()
        if (i >= sends.ready.length()) return
        var j = i * sends.width
        val d = sends.data
        d[j++] = session
        d[j++] = sequence
        d[j++] = p.publicationId
        d[j++] = p.producedUs
        d[j++] = selected
        d[j++] = start
        d[j++] = encoded
        d[j++] = call
        d[j++] = returned
        d[j] = beforeRead
        sends.ready.set(i, 1)
    }
    // Keep nanoTime deadlines in the sender clock domain. Callback stamps use elapsedRealtime.
    fun pace(session: Long, sequence: Long, dueNs: Long, startedNs: Long, wakeUs: Long,
             returnedUs: Long, doneUs: Long) {
        val i = pacing.count.getAndIncrement()
        if (i >= pacing.ready.length()) return
        var j = i * pacing.width
        val d = pacing.data
        d[j++] = session
        d[j++] = sequence
        d[j++] = dueNs
        d[j++] = startedNs
        d[j++] = wakeUs
        d[j++] = returnedUs
        d[j] = doneUs
        pacing.ready.set(i, 1)
        if (i % 256 == 255) sampleCpu(session, sequence, doneUs)
    }

    private fun sampleCpu(session: Long, sequence: Long, doneUs: Long) {
        val i = cpu.count.getAndIncrement()
        if (i >= cpu.ready.length()) return
        val j = i * cpu.width
        cpu.data[j] = session
        cpu.data[j + 1] = sequence
        cpu.data[j + 2] = doneUs
        cpu.data[j + 3] = android.os.Debug.threadCpuTimeNanos()
        cpu.ready.set(i, 1)
    }

    fun write(out: Writer) {
        out.write(if (BuildConfig.CHANGE_AWARE) "db11-sender,B-change-aware\n" else "db11-sender,A-fixed\n")
        cpu.write(out, "db11-sender-cpu")
        pacing.write(out, "db11-pace")
        pubs.write(out, "db11-pub")
        sends.write(out, "db11-send")
    }
}
