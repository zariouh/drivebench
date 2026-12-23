package com.drivebench.controller

internal enum class ConnectionMenuAction(val label: Int) {
    SCAN(R.string.connection_scan),
    DISCONNECT(R.string.connection_disconnect),
    CANCEL(R.string.connection_cancel);

    companion object {
        fun sessionAction(view: LinkView): ConnectionMenuAction? = when {
            view.connected -> DISCONNECT
            !view.offlinePractice -> CANCEL
            else -> null
        }
    }
}
