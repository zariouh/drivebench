package com.drivebench.controller

import android.content.SharedPreferences
import java.lang.reflect.Proxy
import org.junit.Assert.*
import org.junit.Test

class ThrottleDirectionPreferencesTest {
    private class Store(initial: Map<String,Any> = emptyMap()) {
        val values=initial.toMutableMap()
        var applies=0
        fun connect(): SharedPreferences {
            val pending=mutableMapOf<String,Any>()
            val editor=Proxy.newProxyInstance(SharedPreferences.Editor::class.java.classLoader,arrayOf(SharedPreferences.Editor::class.java)) { proxy,method,args ->
                when(method.name) {
                    "putString" -> { pending[args!![0] as String]=args[1]!!;proxy }
                    "apply" -> { values.putAll(pending);pending.clear();applies++;null }
                    else -> error("Unexpected editor operation ${method.name}")
                }
            } as SharedPreferences.Editor
            return Proxy.newProxyInstance(SharedPreferences::class.java.classLoader,arrayOf(SharedPreferences::class.java)) { _,method,_ ->
                when(method.name) { "getAll"->values.toMap();"edit"->editor;else->error("Unexpected preferences operation ${method.name}") }
            } as SharedPreferences
        }
    }
    @Test fun existingUsersAndInvalidStoredValuesSafelyLoadUp() {
        for(initial in listOf(emptyMap(),mapOf(ThrottleDirection.PREFERENCE_KEY to "invalid"),mapOf(ThrottleDirection.PREFERENCE_KEY to false))) {
            val store=Store(initial)
            assertEquals(ThrottleDirection.UP,ThrottleDirectionPreferences(store.connect()).load());assertEquals(0,store.applies)
        }
    }
    @Test fun bothSelectionsSaveImmediatelyAndReloadAcrossFreshConnections() {
        val store=Store();val writer=ThrottleDirectionPreferences(store.connect())
        for(direction in listOf(ThrottleDirection.DOWN,ThrottleDirection.UP,ThrottleDirection.DOWN)) {
            writer.save(direction)
            assertEquals(direction,ThrottleDirectionPreferences(store.connect()).load())
        }
        assertEquals(3,store.applies)
    }
    @Test fun savingDirectionPreservesCalibrationHapticsAndPairingPreferences() {
        val initial=mapOf("adaptive_pedal_travel_dp" to 120f,"adaptive_pedal_crossover_dp" to 35f,
            "neutral_haptic_intensity" to "STRONG","pedal_vibration_enabled" to false,"paired_identity" to "preserve")
        val store=Store(initial);ThrottleDirectionPreferences(store.connect()).save(ThrottleDirection.DOWN)
        for((key,value) in initial) assertEquals(value,store.values[key])
        assertEquals(initial.size+1,store.values.size)
    }
}
