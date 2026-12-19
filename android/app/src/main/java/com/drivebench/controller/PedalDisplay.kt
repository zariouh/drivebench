package com.drivebench.controller

import android.content.Context
import android.content.SharedPreferences
import androidx.core.content.edit

internal enum class PedalFill(val key: String, val label: Int) {
    TOUCH_THROTTLE("invert_touch_throttle_fill", R.string.invert_touch_throttle_fill),
    TOUCH_BRAKE("invert_touch_brake_fill", R.string.invert_touch_brake_fill),
    GYRO_THROTTLE("invert_gyro_throttle_fill", R.string.invert_gyro_throttle_fill),
    GYRO_BRAKE("invert_gyro_brake_fill", R.string.invert_gyro_brake_fill)
}

internal class PedalDisplay(private val prefs: SharedPreferences) {
    // Publish a new snapshot only on settings changes. The render thread never reads preferences.
    @Volatile var inverted: Set<PedalFill> = PedalFill.entries.filterTo(mutableSetOf()) { prefs.getBoolean(it.key, false) }
        private set

    fun setInverted(fill: PedalFill, enabled: Boolean) {
        inverted = if (enabled) inverted + fill else inverted - fill
        prefs.edit { putBoolean(fill.key, enabled) }
    }

    fun beginLaunch(context: Context): Boolean {
        val key = "pedal_guidance_seen"
        if (prefs.getBoolean(key, false)) return false
        // An upgrade from a release without this preference is not a first launch.
        val info = context.packageManager.getPackageInfo(context.packageName, 0)
        prefs.edit { putBoolean(key, true) }
        return info.firstInstallTime == info.lastUpdateTime
    }
}
