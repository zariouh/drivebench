package com.drivebench.controller

/** Serializes one framework request. The adapter is injected for lifecycle and failure tests. */
internal class ScopedWifiLease(
    private val enabled: Boolean,
    private val supported: Boolean,
    private val createLock: () -> Lock?,
    private val nowUs: () -> Long,
    private val log: (String) -> Unit
) {
    interface Lock {
        val isHeld: Boolean
        fun acquire()
        fun release()
    }

    private var lock: Lock? = null
    private var held: Boolean? = false
    private var closed = false
    private var connectionActive = false
    private val history = ArrayDeque<String>()
    private val configuration = "enabled=$enabled supported=$supported mode=WIFI_MODE_FULL_LOW_LATENCY"

    init { record("configured") }

    @Synchronized
    fun beginPairing() {
        if (closed || connectionActive) return
        connectionActive = true
        val reason = when {
            !enabled -> "disabled by build configuration"
            !supported -> "unavailable before Android 10 (API 29)"
            else -> null
        }
        if (reason == null) acquire()
        else record("acquisition skipped ($reason)")
    }

    @Synchronized
    fun endConnection(reason: String) {
        if (!connectionActive || closed) return
        connectionActive = false
        if (held != false) release(reason)
        else record("connection ended ($reason)")
    }

    @Synchronized
    fun close() {
        if (closed) return
        closed = true
        if (held != false) release("owner disposed")
        else record("owner disposed")
    }

    @Synchronized
    fun retryCleanup() {
        if (!connectionActive && held != false) release("connection service stopped")
    }

    private fun acquire() {
        try {
            val request = lock ?: createLock()?.also { lock = it }
            if (request == null) {
                record("acquisition skipped (WifiManager unavailable)")
                return
            }
            val alreadyHeld = request.isHeld
            if (!alreadyHeld) request.acquire()
            held = request.isHeld
            record(when {
                held != true -> "acquisition failed (framework lock not held)"
                alreadyHeld -> "request already held (pairing began)"
                else -> "acquired (pairing began)"
            })
        } catch (error: RuntimeException) {
            refreshHeld()
            record("acquisition failed (${error.javaClass.simpleName})")
            if (held != false) release("failed acquisition cleanup")
        }
    }

    private fun release(reason: String) {
        try {
            val request = checkNotNull(lock)
            if (request.isHeld) request.release()
            held = request.isHeld
            record(if (held == false) "released ($reason)" else "release failed ($reason, framework lock still held)")
        } catch (error: RuntimeException) {
            refreshHeld()
            record("release failed ($reason, ${error.javaClass.simpleName})")
        }
    }

    private fun refreshHeld() {
        held = try { lock?.isHeld ?: false } catch (_: RuntimeException) { null }
    }

    private fun record(event: String) {
        val entry = "elapsedUs=${nowUs()} $event held=${held ?: "unknown"}"
        if (history.size == 8) history.removeFirst()
        history.addLast(entry)
        log("$configuration $entry")
    }

    @Synchronized
    fun report(): String = "Wi-Fi lock request state ($configuration, pairing through connection teardown, platform effect unverified)\n" +
        history.joinToString("\n")
}
