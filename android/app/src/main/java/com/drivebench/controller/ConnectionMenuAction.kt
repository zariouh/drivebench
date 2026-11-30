package com.drivebench.controller

internal enum class ConnectionMenuAction(val label: Int) {
    RECONNECT(R.string.connection_reconnect),
    ADDRESS(R.string.connection_address),
    FORGET(R.string.connection_forget),
    SCAN(R.string.connection_scan),
    PASTE(R.string.connection_paste),
    STOP_CONTROLS(R.string.cockpit_stop_driving),
    RESUME_CONTROLS(R.string.cockpit_resume_driving),
    DETAILS(R.string.connection_details),
    DISCONNECT(R.string.connection_disconnect),
    CANCEL(R.string.connection_cancel);

    companion object {
        fun available(view: LinkView, canReconnect: Boolean): List<ConnectionMenuAction> = buildList {
            if (view.offlinePractice) {
                if (canReconnect) {
                    add(RECONNECT)
                    add(ADDRESS)
                    add(FORGET)
                }
                add(SCAN)
                add(PASTE)
            }
            add(DETAILS)
            if (view.connected) {
                if (view.phase.hasIntent) add(STOP_CONTROLS)
                else if (view.phase == DrivePhase.PAUSED) add(RESUME_CONTROLS)
                add(DISCONNECT)
            }
            else if (!view.offlinePractice) add(CANCEL)
        }
    }
}
