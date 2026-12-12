package com.drivebench.controller

import java.io.DataInputStream
import java.io.DataOutputStream
import java.lang.management.ManagementFactory
import java.net.DatagramSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.nio.file.Files
import java.nio.file.Path
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.Base64
import java.util.concurrent.atomic.AtomicReference
import java.util.concurrent.locks.LockSupport
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager
import kotlin.concurrent.thread

private fun us() = System.nanoTime() / 1_000
private fun frame(input: DataInputStream): String {
    val size = input.readUnsignedShort()
    require(size in 2..4096)
    return String(ByteArray(size).also { input.readFully(it) }, Charsets.UTF_8)
}
private fun frame(output: DataOutputStream, text: String) {
    val bytes = text.toByteArray(Charsets.UTF_8)
    output.writeShort(bytes.size)
    output.write(bytes)
    output.flush()
}
private fun string(frame: String, field: String): String {
    val escaped = Regex("\"$field\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"")
        .find(frame)?.groupValues?.get(1) ?: error("Missing string field $field")
    return Regex("\\\\u([0-9a-fA-F]{4})").replace(escaped) { it.groupValues[1].toInt(16).toChar().toString() }
}
private fun number(frame: String, field: String) = Regex("\"$field\"\\s*:\\s*([0-9]+)")
    .find(frame)?.groupValues?.get(1)?.toLong() ?: error("Missing integer field $field")
private fun flag(frame: String, field: String) = Regex("\"$field\"\\s*:\\s*(true|false)")
    .find(frame)?.groupValues?.get(1)?.toBooleanStrict() ?: error("Missing flag $field")

private fun configureWindowsReplayTimer() {
    if (!System.getProperty("os.name").startsWith("Windows")) return
    // Windows HotSpot parks in millisecond units. Request finer process-local timing
    // for the stand-in, preserving the actual Android algorithm in UdpPacing.kt.
    val api = Class.forName("com.sun.jna.NativeLibrary")
    val library = api.getMethod("getInstance", String::class.java).invoke(null, "winmm")
    fun period(name: String): Int {
        val function = api.getMethod("getFunction", String::class.java).invoke(library, name)
        return function.javaClass.getMethod("invokeInt", Array<Any>::class.java)
            .invoke(function, arrayOf<Any>(1)) as Int
    }
    check(period("timeBeginPeriod") == 0) { "Could not request Windows replay timer resolution" }
    Runtime.getRuntime().addShutdownHook(Thread { period("timeEndPeriod") })
}

private class Exchange {
    @Volatile var snapshot = PhoneSnapshot()
    @Volatile var open = true
    @Volatile var begin = Long.MAX_VALUE
    @Volatile var end = Long.MAX_VALUE
    fun measuring(at: Long) = at >= begin && at < end
}

// Thread-local bounded buffers, no per-row I/O during capture.
private class Rows(private val columns: Int) {
    private val data = LongArray(columns * 30_000)
    private var index = 0
    fun sender(seq: Long, awake: Long, due: Long, encode: Long, start: Long, finished: Long, snapshot: Long, armed: Boolean) {
        check(index <= data.size - columns)
        data[index++] = seq; data[index++] = awake; data[index++] = due; data[index++] = encode
        data[index++] = start; data[index++] = finished; data[index++] = snapshot; data[index++] = if (armed) 1 else 0
    }
    fun feedback(seq: Long, echoed: Long, arrival: Long, validated: Long, processed: Long) {
        check(index <= data.size - columns)
        data[index++] = seq; data[index++] = echoed; data[index++] = arrival
        data[index++] = validated; data[index++] = processed
    }
    fun publication(now: Long, scheduled: Long, done: Long) {
        check(index <= data.size - columns)
        data[index++] = now; data[index++] = scheduled; data[index++] = done
    }
    fun write(path: Path, header: String) = Files.newBufferedWriter(path).use { out ->
        out.appendLine(header)
        for (i in 0 until index) {
            out.append(data[i].toString())
            out.append(if (i % columns == columns - 1) '\n' else ',')
        }
    }
}

fun main(args: Array<String>) {
    configureWindowsReplayTimer()
    val markers = Path.of(args[0])
    val evidence = Path.of(args[1])
    val durationUs = args[2].toLong() * 1_000_000
    val warmUs = args[3].toLong() * 1_000_000
    require(durationUs in 3_000_000..120_000_000 && warmUs in 1_000_000..20_000_000)
    val invite = PairInfo.parse(Files.readString(markers.resolve("invite")))
    require(invite.endpoint.host == "10.0.2.2")
    val trust = object : X509TrustManager {
        override fun getAcceptedIssuers() = emptyArray<X509Certificate>()
        override fun checkClientTrusted(chain: Array<out X509Certificate>, authType: String) = error("No client certificates")
        override fun checkServerTrusted(chain: Array<out X509Certificate>, authType: String) {
            val leaf = chain.first()
            check(LanWire.certificateMatches(leaf.encoded, invite.pin))
            leaf.checkValidity()
        }
    }
    val context = SSLContext.getInstance("TLS").apply { init(null, arrayOf<TrustManager>(trust), SecureRandom()) }
    val raw = Socket("127.0.0.1", invite.endpoint.port).apply { tcpNoDelay = true; soTimeout = 4000 }
    val tls = context.socketFactory.createSocket(raw, invite.endpoint.host, invite.endpoint.port, true) as SSLSocket
    tls.startHandshake()
    val input = DataInputStream(tls.inputStream)
    val output = DataOutputStream(tls.outputStream)
    frame(output, """{"v":1,"recovery":4,"automaticControls":1,"gameButton":2,"posture":1,"resume":false,"name":"Cross-phase replay","token":"${invite.token}"}""")
    val welcome = frame(input)
    check(string(welcome,"type") == "welcome" && number(welcome,"gameButton") == 2L)
    val session = number(welcome,"session")
    val udp = DatagramSocket().apply { connect(raw.inetAddress, number(welcome,"inputPort").toInt()); soTimeout = 250 }
    val sender = ReplayEncoder(session, Base64.getDecoder().decode(string(welcome,"inputKey")))
    val decoder = ReplayFeedback(session, Base64.getDecoder().decode(string(welcome,"statusKey")))
    val state = SessionCoordinator(PauseHistory())
    val link = Exchange()
    val startRows = Rows(8)
    val feedbackRows = Rows(5)
    val publications = Rows(3)
    val fault = AtomicReference<Throwable>()
    state.connected(us(), postureSupported = true)

    fun worker(name: String, action: () -> Unit) = thread(name = name) {
        try { action() } catch (error: Throwable) {
            if (link.open) fault.compareAndSet(null, error)
        }
    }
    val controls = worker("replay-control") {
        while (link.open) {
            check(string(frame(input), "type") == "tick")
            val phone2 = us()
            val (command, epoch) = state.controlRequest(link.snapshot, us())
            frame(output, """{"phone2":$phone2,"phone3":${us()},"command":"${command.name}","request":${command.id},"gyro":${command.gyro},"epoch":$epoch}""")
            val ack = frame(input)
            check(string(ack,"type") == "ack")
            val at = us()
            state.ack(ControlAck(flag(ack,"armed"),flag(ack,"ready"),flag(ack,"sync"),number(ack,"epoch"),
                number(ack,"command"),string(ack,"reason"),flag(ack,"real"),flag(ack,"recovering"),number(ack,"recoveries"),
                flag(ack,"terminal"),flag(ack,"postureSuspended")),at,link.snapshot)
        }
    }
    val feedback = worker("replay-feedback") {
        val buffer = ByteArray(256)
        val datagram = java.net.DatagramPacket(buffer, buffer.size)
        var last = 0L
        while (link.open) {
            datagram.length = buffer.size
            try { udp.receive(datagram) } catch (_: SocketTimeoutException) { continue }
            val received = us()
            if (!decoder.decode(buffer, datagram.offset, datagram.length) || decoder.sequence <= last) continue
            val validated = us()
            last = decoder.sequence
            state.feedback(decoder.echoed,decoder.flags,validated,decoder.sequence,received,decoder.receivedUs,decoder.sentUs,decoder.echoedUs)
            val finished = us()
            if (link.measuring(received)) feedbackRows.feedback(last,decoder.echoed,received,validated,finished)
        }
    }
    val inputOwner = worker("replay-input-owner") {
        val engine = ControlEngine()
        var touch = false
        var due = us()
        while (link.open) {
            val now = us()
            val view = state.view
            engine.bindConnection(view)
            if (view.armed && !touch) {
                touch = engine.down(7, Role.STEER, 100f, 160f)
                engine.down(13, Role.PEDALS, 450f, 240f)
            }
            if (!view.armed) touch = false
            if (touch) {
                val elapsed = (now - link.begin).coerceAtLeast(0)
                val drift = ((elapsed / 8_000) % 81).toFloat() - 40f
                engine.move(7, 100f + drift, 160f)
                engine.move(13, 450f, 190f)
            }
            // Keep TLS, encoding, and feedback warm. Enable the real neutral gate at the measured boundary.
            if (link.measuring(now)) {
                engine.inputForSession(view, now, now, 0, focused = true)?.let { link.snapshot = it }
                publications.publication(now,due,us())
            }
            due = now + 8_000
            while (link.open) {
                val rest = due - us()
                if (rest <= 0) break
                LockSupport.parkNanos(rest * 1_000)
            }
        }
    }
    val sends = worker("replay-udp-sender") {
        var seq = 0L
        runPacedUdpSender({ UdpRate.EXPERIMENT_120 }) send@{ awake, deadline ->
            if (!link.open) return@send false
            val p = link.snapshot
            val at = us()
            val plan = sender.plan(state,p,at) ?: return@send true
            plan.disconnect?.let { error("Replay session retired: $it") }
            val encoded = sender.encode(++seq,plan,p,at)
            if (!state.sending(seq,plan,at)) return@send true
            val start = us()
            udp.send(encoded)
            val finished = us()
            if (link.measuring(at)) startRows.sender(seq,awake/1_000,deadline/1_000,at,start,finished,p.producedUs,plan.armed)
            true
        }
    }

    val os = ManagementFactory.getPlatformMXBean(com.sun.management.OperatingSystemMXBean::class.java)
    val gc = ManagementFactory.getGarbageCollectorMXBeans()
    val elapsedStart = us()
    while (us() - elapsedStart < warmUs && fault.get() == null) Thread.sleep(50)
    val now = us()
    val gcStart = gc.associate { it.name to it.collectionCount }
    val cpuStart = os.processCpuTime
    link.end = now + durationUs
    link.begin = now
    Files.writeString(markers.resolve("start"), now.toString())
    while (us() < link.end && fault.get() == null) Thread.sleep(30)
    val end = us()
    val armed = state.view.armed
    val recoveries = state.acceptedRecoveries
    val cpu = os.processCpuTime - cpuStart
    link.open = false
    Files.writeString(markers.resolve("stop"), end.toString())
    Thread.sleep(250) // Leave the control connection up for the final Receiver snapshot.
    udp.close()
    tls.close()
    for (worker in listOf(controls,feedback,inputOwner,sends)) { worker.join(4000); check(!worker.isAlive) }
    startRows.write(evidence.resolve("sender.csv"), "seq,awake_us,due_us,plan_us,send_us,returned_us,snapshot_us,armed")
    feedbackRows.write(evidence.resolve("feedback.csv"), "seq,echoed,arrival_us,authenticated_us,processed_us")
    publications.write(evidence.resolve("publication.csv"), "at_us,due_us,done_us")
    Files.writeString(evidence.resolve("peer.txt"), "measurement_us=${end-now} armed_end=$armed recoveries=$recoveries java_cpu_ms=${cpu/1_000_000.0} gc=${gc.joinToString { "${it.name}:${it.collectionCount-gcStart.getValue(it.name)}" }}\n")
    fault.get()?.let { throw it }
    check(armed)
}
