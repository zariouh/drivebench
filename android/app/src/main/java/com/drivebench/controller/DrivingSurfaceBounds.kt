package com.drivebench.controller

internal const val CONTROL_GAP_DP = 8f

/** The seam only gates a new contact. The dispatcher keeps an acquired role by pointer ID. */
internal fun drivingRoleAt(mode: DrivingMode, width: Float, height: Float, x: Float, y: Float): Role? {
    if (!(x >= 0f && x < width && y >= 0f && y < height)) return null
    return when {
        x < width / 2 - CONTROL_GAP_DP / 2 -> if (mode == DrivingMode.TOUCH) Role.STEER else Role.BRAKE
        x >= width / 2 + CONTROL_GAP_DP / 2 -> if (mode == DrivingMode.TOUCH) Role.PEDALS else Role.THROTTLE
        else -> null
    }
}
