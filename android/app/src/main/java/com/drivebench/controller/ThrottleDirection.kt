package com.drivebench.controller

/** Transforms origin-relative screen movement, never an already calculated pedal value. */
enum class ThrottleDirection {
    UP, DOWN;
    fun accelerationDistance(upwardDp: Float)=if(this==UP) upwardDp else -upwardDp
    companion object {
        const val PREFERENCE_KEY="adaptive_throttle_direction"
        fun fromStored(value: Any?): ThrottleDirection=entries.firstOrNull { it.name==value } ?: UP
    }
}
