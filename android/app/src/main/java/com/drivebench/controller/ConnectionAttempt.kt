package com.drivebench.controller

/** Owned by PhoneLink from interface selection through socket teardown. Mutations use its connection gate. */
internal class ConnectionAttempt(
    private val beginRequest: () -> Unit,
    private val endRequest: (String) -> Unit
) {
    class Token

    @Volatile private var active: Token? = null

    fun start(launch: (Token) -> Unit) {
        check(active == null)
        val token = Token()
        beginRequest()
        active = token
        try {
            launch(token)
        } catch (error: RuntimeException) {
            end("pairing worker failed to start")
            throw error
        }
    }

    val isActive get() = active != null

    fun isCurrent(token: Token) = active === token

    fun end(reason: String, token: Token? = null) {
        if (active == null || token != null && !isCurrent(token)) return
        active = null
        endRequest(reason)
    }
}
