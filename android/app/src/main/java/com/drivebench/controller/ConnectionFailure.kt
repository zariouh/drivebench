package com.drivebench.controller

enum class ConnectionStep(val label: String) {
    WIFI_SELECTION("Wi-Fi selection"), TLS_CONTEXT("Secure setup"), WIFI_BIND("Wi-Fi socket binding"),
    TCP_CONNECT("PC connection"), TLS_WRAP("Secure socket"), TLS_HANDSHAKE("Secure handshake"),
    PAIR_SEND("Pairing request"), PC_APPROVAL("PC approval"), SESSION_SETUP("Session setup"),
    UDP_BIND("Input socket binding"), INPUT_CHANNEL("Input channel"), CONTROL_READ("PC control reply"),
    CONTROL_WRITE("Phone control reply"), UDP_SEND("Input send"), UDP_FEEDBACK("Input feedback"),
    CONNECTION_SERVICE("Background connection service"), INVITATION("Pairing invitation"), USB_SELECTION("USB interface selection"), USB_BIND("USB socket binding"),
    USB_LOST("USB interface lost"), USB_TCP_BIND("USB TCP socket binding"),
    USB_UDP_BIND("USB UDP socket binding"), USB_ROUTING("USB scope verification"),
    ENDPOINT_VALIDATION("Connection address validation"), RECONNECT_AUTH("Saved pairing authentication")
}

/** Only explicit stage labels and scrubbed exception text enter this report. Never log packets/QRs. */
class ConnectionTrace {
    private val gate=Any()
    private val events=ArrayDeque<String>()
    private var failure=""
    private val started = System.nanoTime()
    private fun timestamp() = "+${(System.nanoTime() - started) / 1_000_000} ms"
    fun reset()=synchronized(gate) { events.clear();failure="" }
    fun event(text: String)=synchronized(gate) {
        if(events.size>=24) events.removeFirst()
        events.addLast("${timestamp()} ${scrub(text).take(200)}")
    }
    fun fail(step: ConnectionStep,error: Throwable): String = synchronized(gate) {
        val deepest = error.connectionCauses().last()
        val detail=scrub(deepest.message ?: "No error text supplied")
        failure="${step.name}: ${deepest.javaClass.simpleName}: $detail".take(220)
        if(events.size>=24) events.removeFirst()
        events.addLast("${timestamp()} FAILED ${step.name}")
        failure
    }
    fun guidance(step: ConnectionStep): String = when (step) {
        ConnectionStep.PC_APPROVAL -> "PC connection was not accepted. Check Receiver and retry."
        ConnectionStep.RECONNECT_AUTH -> "Saved pairing was not accepted. Check Receiver and retry. If trust was revoked, forget this PC and pair again."
        ConnectionStep.ENDPOINT_VALIDATION -> "This address is invalid for the selected connection. Scan a fresh QR from Receiver in the matching mode."
        ConnectionStep.CONNECTION_SERVICE -> "Could not start the connection service · tap Connect to retry"
        ConnectionStep.WIFI_SELECTION, ConnectionStep.WIFI_BIND -> "Wi-Fi connection unavailable. Check both devices are on the same local network, then retry."
        ConnectionStep.USB_SELECTION -> "Connect a USB data cable, enable USB tethering, and open Receiver in USB mode."
        ConnectionStep.USB_BIND, ConnectionStep.USB_TCP_BIND, ConnectionStep.USB_UDP_BIND -> "This phone could not bind to USB tethering. Check the cable, USB settings and Android compatibility."
        ConnectionStep.USB_ROUTING -> "USB route could not be verified. Reopen Receiver, select its USB adapter and scan a fresh QR."
        ConnectionStep.USB_LOST -> "USB connection lost. Check the cable and tethering, then reconnect."
        ConnectionStep.TCP_CONNECT -> "PC could not be reached. Start Receiver, check the saved address, then retry or use QR pairing."
        ConnectionStep.TLS_HANDSHAKE -> "Secure PC verification failed. Check the Receiver identity; a changed identity requires a new QR."
        ConnectionStep.CONTROL_READ, ConnectionStep.CONTROL_WRITE, ConnectionStep.UDP_SEND, ConnectionStep.UDP_FEEDBACK ->
            "Disconnected from PC. Check Receiver and tap Connect."
        else -> "Connection interrupted. Retry from Connect. See Connection details for the recorded failure."
    }
    fun report(version: String): String = synchronized(gate) {
        buildString {
            append("DriveBench Android ").append(scrub(version)).append('\n')
            append("Connection steps:\n");events.forEach { append("- ").append(it).append('\n') }
            if(failure.isNotEmpty()) append("Error: ").append(failure).append('\n')
        }.take(7000)
    }
    companion object {
        fun scrub(value: String): String = value
            .replace(Regex("drivebench://[^\\s]+",RegexOption.IGNORE_CASE),"[pairing text removed]")
            .replace(Regex("[A-Za-z0-9_+/=-]{40,}"),"[credential removed]")
            .replace(Regex("[\\r\\n\\t]+")," ")
    }
}

private fun Throwable.connectionCauses(): List<Throwable> {
    val causes = mutableListOf<Throwable>()
    var next: Throwable? = this
    while (next != null && causes.size < 6 && causes.none { it === next }) {
        causes.add(next)
        next = next.cause
    }
    return causes
}

/** Shareable failure evidence uses local stage and type names. Exception messages can contain a QR or key. */
internal enum class PairingOutcome { FAILED, WIFI_UNAVAILABLE, USB_UNAVAILABLE, INCOMPATIBLE, NETWORK_LOST }

internal data class PairingFailure(val elapsedUs: Long, val step: ConnectionStep, val outcome: PairingOutcome,
                                  val exceptionTypes: List<String>, val socketCode: String?) {
    companion object {
        private val socketCodes = Regex("""\b(ECONNREFUSED|ECONNRESET|ETIMEDOUT|ENETUNREACH|EHOSTUNREACH|EACCES|EPERM|EADDRNOTAVAIL|ENOPROTOOPT|ENODEV)\b""")
        fun socketCode(error: Throwable?) = error?.connectionCauses().orEmpty().asReversed()
            .firstNotNullOfOrNull { socketCodes.find(it.message.orEmpty())?.value }

        fun capture(at: Long, step: ConnectionStep, outcome: PairingOutcome, error: Throwable? = null): PairingFailure {
            val causes = error?.connectionCauses().orEmpty()
            val code = socketCode(error)
            return PairingFailure(at, step, outcome, causes.map { it.javaClass.simpleName.take(96) }, code)
        }
    }
}
