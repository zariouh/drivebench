package com.drivebench.controller

import android.content.SharedPreferences
import java.lang.reflect.Proxy
import org.junit.Assert.*
import org.junit.Test

class NeutralHapticPreferencesTest {
    /** Minimal SharedPreferences contract fake; production serialization and save/load code run unchanged. */
    private class Store(initial: Map<String,Any> = emptyMap()) {
        val values=initial.toMutableMap()
        var applies=0
        fun connect(): SharedPreferences {
            val pending=mutableMapOf<String,Any>()
            val editor=Proxy.newProxyInstance(SharedPreferences.Editor::class.java.classLoader,
                arrayOf(SharedPreferences.Editor::class.java)) { proxy,method,args ->
                when(method.name) {
                    "putBoolean","putInt","putString" -> { pending[args!![0] as String]=args[1]!!;proxy }
                    "apply" -> { values.putAll(pending);pending.clear();applies++;null }
                    else -> error("Unexpected editor call: ${method.name}")
                }
            } as SharedPreferences.Editor
            return Proxy.newProxyInstance(SharedPreferences::class.java.classLoader,arrayOf(SharedPreferences::class.java)) { _,method,_ ->
                when(method.name) { "getAll"->values.toMap();"edit"->editor;else->error("Unexpected preferences call: ${method.name}") }
            } as SharedPreferences
        }
    }
    @Test fun productionAdapterReloadsEverySelectionThroughAFreshPreferencesConnection() {
        val store=Store(mapOf("travel" to 76f))
        val writer=NeutralHapticPreferences(store.connect())
        for(enabled in listOf(false,true)) for(intensity in HapticIntensity.entries) for(duration in 10..30 step 5) {
            val selected=NeutralHapticSettings(enabled,intensity,duration)
            writer.save(selected)
            assertEquals(selected,NeutralHapticPreferences(store.connect()).load())
        }
        assertEquals(30,store.applies);assertEquals(76f,store.values["travel"])
    }
    @Test fun productionAdapterMigratesOldEnableFlagAndSavesBeforeDialogDone() {
        val store=Store(mapOf("pedal_vibration_enabled" to false))
        val preferences=NeutralHapticPreferences(store.connect())
        assertFalse(preferences.load().enabled)
        val selected=NeutralHapticSettings(true,HapticIntensity.MEDIUM,20)
        preferences.save(selected)
        assertEquals(1,store.applies);assertEquals(selected,preferences.load())
    }
}
