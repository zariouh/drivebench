package com.drivebench.controller

internal enum class ConnectionMenuAction(val label: Int) {
    RECONNECT(R.string.connection_reconnect),
    ADDRESS(R.string.connection_address),
    FORGET(R.string.connection_forget),
    SCAN(R.string.connection_scan),
    PASTE(R.string.connection_paste),
    DETAILS(R.string.connection_details),
    DISCONNECT(R.string.connection_disconnect),
    CANCEL(R.string.connection_cancel);

    companion object {
        // Re-evaluate live eligibility on every refresh and click. Only the
        // ordered action sets are constant, never the connection or credentials.
        private val offline = listOf(SCAN, PASTE, DETAILS)
        private val saved = listOf(RECONNECT, ADDRESS, FORGET, SCAN, PASTE, DETAILS)
        private val active = listOf(DETAILS, DISCONNECT)
        private val pending = listOf(DETAILS, CANCEL)

        fun available(view: LinkView, canReconnect: Boolean): List<ConnectionMenuAction> = when {
            view.connected -> active
            !view.offlinePractice -> pending
            canReconnect -> saved
            else -> offline
        }
    }
}
