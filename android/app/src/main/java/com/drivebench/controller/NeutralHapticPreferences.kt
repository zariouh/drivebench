package com.drivebench.controller

import android.content.SharedPreferences
import androidx.core.content.edit

/** The same private controls preferences used at startup and on each UI change. */
class NeutralHapticPreferences(private val preferences: SharedPreferences) {
    fun load()=NeutralHapticSettings.fromPreferences(preferences.all)
    fun save(settings: NeutralHapticSettings) {
        // Updates the in-memory preferences immediately and flushes asynchronously.
        preferences.edit {
            settings.preferenceValues().forEach { (key,value) ->
                when(value) { is Boolean->putBoolean(key,value);is String->putString(key,value);is Int->putInt(key,value) }
            }
        }
    }
}
