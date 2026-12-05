package com.drivebench.controller

/** Resolves compile-time-disabled probe references without packaging the ART recorder. */
@Suppress("UNUSED_PARAMETER")
internal class ArtLabTrace {
    object Stage {
        const val TOUCH_EVENT_AGE = 0
        const val TOUCH_DISPATCH = 0
        const val INPUT_PUBLICATION = 0
        const val SENSOR_DELIVERY = 0
        const val SENSOR_CALLBACK = 0
        const val SENSOR_SAMPLE_GAP = 0
        const val GYRO_CALCULATION = 0
        const val GYRO_SAMPLE_TO_PUBLICATION = 0
        const val SENDER_WAKE_LATENESS = 0
        const val SENDER_PLAN = 0
        const val PACKET_ENCODING = 0
        const val INPUT_AUTHENTICATION = 0
        const val INPUT_MAC_SETUP = 0
        const val FIRST_SNAPSHOT_TO_SEND = 0
        const val SOCKET_SEND = 0
        const val FEEDBACK_AUTHENTICATION = 0
        const val FEEDBACK_STATE = 0
    }

    companion object {
        val active: ArtLabTrace? get() = null
        fun nowUs() = 0L
    }

    fun add(stage: Int, end: Long, duration: Long) = Unit
    fun elapsed(stage: Int, start: Long) = Unit
}
