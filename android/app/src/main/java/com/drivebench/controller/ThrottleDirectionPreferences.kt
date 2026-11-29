package com.drivebench.controller

import android.content.SharedPreferences
import androidx.core.content.edit

class ThrottleDirectionPreferences(private val preferences: SharedPreferences) {
    fun load()=ThrottleDirection.fromStored(preferences.all[ThrottleDirection.PREFERENCE_KEY])
    fun save(direction: ThrottleDirection) {
        preferences.edit { putString(ThrottleDirection.PREFERENCE_KEY,direction.name) }
    }
}
