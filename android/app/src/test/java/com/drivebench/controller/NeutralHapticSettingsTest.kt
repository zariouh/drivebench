package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class NeutralHapticSettingsTest {
    private val adjustable=HapticCapabilities(true,true,true)
    private val fixed=HapticCapabilities(true,true,false)

    @Test fun upgradeDefaultsRetainTheWorkingPulse() {
        val settings=NeutralHapticSettings.fromPreferences(emptyMap<String,Any>())
        assertTrue(settings.enabled);assertEquals(HapticIntensity.LIGHT,settings.intensity)
        assertEquals(HapticPulseSpec(15,48),settings.pulse(adjustable))
        assertEquals(HapticPulseSpec(15,-1),settings.pulse(fixed))
    }
    @Test fun previousDisabledPreferenceSurvivesUpgrade() {
        val restored=NeutralHapticSettings.fromPreferences(mapOf("pedal_vibration_enabled" to false))
        assertFalse(restored.enabled);assertEquals(15,restored.durationMs)
        assertNull(restored.pulse(adjustable))
    }
    @Test fun allSavedSelectionsReloadIntoANewSettingsInstance() {
        for(enabled in listOf(false,true)) for(intensity in HapticIntensity.entries) for(duration in 10..30 step 5) {
            val selected=NeutralHapticSettings(enabled,intensity,duration)
            // Mirrors SharedPreferences.all: Boolean, String and Int, copied into a fresh store snapshot.
            val persisted=HashMap<String,Any>().apply { putAll(selected.preferenceValues()) }
            val restarted=NeutralHapticSettings.fromPreferences(persisted.toMap())
            assertEquals(selected,restarted)
            assertEquals(selected.pulse(adjustable),restarted.pulse(adjustable))
        }
    }
    @Test fun writesDoNotReplaceOtherControlOrConnectionPreferences() {
        val store=mutableMapOf<String,Any>("travel" to 76f,"paired_identity" to "keep")
        store.putAll(NeutralHapticSettings(false,HapticIntensity.STRONG,25).preferenceValues())
        assertEquals(76f,store["travel"]);assertEquals("keep",store["paired_identity"])
        assertEquals(5,store.size)
    }
    @Test fun malformedPreferencesFailToSafeDefaults() {
        val restored=NeutralHapticSettings.fromPreferences(mapOf(
            NeutralHapticSettings.ENABLED_KEY to "false",NeutralHapticSettings.INTENSITY_KEY to "UNKNOWN",
            NeutralHapticSettings.DURATION_KEY to 15L))
        assertEquals(NeutralHapticSettings(),restored)
    }
    @Test fun durationIsBoundedAndQuantizedBeforeSavingAndPlaying() {
        for(value in listOf(Int.MIN_VALUE,-5,0,9,10,12,13,17,18,29,30,31,Int.MAX_VALUE)) {
            val settings=NeutralHapticSettings(durationMs=value)
            val saved=settings.preferenceValues()[NeutralHapticSettings.DURATION_KEY] as Int
            val spec=settings.pulse(adjustable)!!
            assertTrue(saved in 10..30);assertEquals(0,saved%5);assertEquals(saved,spec.durationMs)
        }
    }
    @Test fun amplitudePresetsAreDistinctAndWithinNativeRange() {
        val amplitudes=HapticIntensity.entries.map { NeutralHapticSettings(intensity=it).pulse(adjustable)!!.amplitude }
        assertEquals(listOf(48,128,224),amplitudes);assertTrue(amplitudes.all { it in 1..255 })
    }
    @Test fun unsupportedIntensityUsesOneHonestFallbackWithoutChangingDuration() {
        val pulses=HapticIntensity.entries.map { NeutralHapticSettings(intensity=it,durationMs=20).pulse(fixed) }
        assertEquals(1,pulses.toSet().size);assertEquals(HapticPulseSpec(20,-1),pulses.first())
    }
    @Test fun unavailableHardwareOrDisabledPreferenceProducesNoPulse() {
        assertNull(NeutralHapticSettings().pulse(HapticCapabilities(ready=true)))
        assertNull(NeutralHapticSettings(enabled=false).pulse(adjustable))
    }
    @Test fun capabilityFallbackDoesNotOverwriteTheUsersSavedIntensity() {
        val selected=NeutralHapticSettings(intensity=HapticIntensity.STRONG)
        assertEquals(-1,selected.pulse(fixed)!!.amplitude)
        assertEquals(224,NeutralHapticSettings.fromPreferences(selected.preferenceValues()).pulse(adjustable)!!.amplitude)
    }

    private class PreviewHarness {
        val tasks=mutableListOf<Runnable>()
        val removed=mutableListOf<Runnable>()
        val delays=mutableListOf<Long>()
        val preview=HapticSettingsPreview({ task,delay -> tasks.add(task);delays.add(delay);true },{ removed.add(it) })
    }
    @Test fun previewDoesNotFireOnConstructionAndRapidChangesCoalesceToLatest() {
        val h=PreviewHarness();val pulses=mutableListOf<Int>()
        assertTrue(h.tasks.isEmpty())
        h.preview.request { pulses.add(10) };h.preview.request { pulses.add(15) };h.preview.request { pulses.add(20) }
        // Even a removed callback racing execution must not vibrate.
        h.tasks.forEach { it.run() }
        assertEquals(listOf(20),pulses);assertEquals(2,h.removed.size)
        assertEquals(listOf(60L,60L,60L),h.delays)
    }
    @Test fun dismissalDisableAndBackgroundCanCancelPendingPreview() {
        val h=PreviewHarness();var pulses=0
        repeat(3) { h.preview.request { pulses++ };h.preview.cancel() }
        h.tasks.forEach { it.run() };assertEquals(0,pulses)
        h.preview.request { pulses++ };h.tasks.last().run();h.tasks.last().run()
        assertEquals(1,pulses)
    }
    @Test fun rejectedSchedulingDoesNotReplayAnOldPreview() {
        var queued: Runnable?=null;var pulses=0
        val preview=HapticSettingsPreview({ task,_ -> queued=task;false },{})
        preview.request { pulses++ };queued!!.run();assertEquals(0,pulses)
    }
    @Test fun previewAndLivePulseUseTheLatestSelection() {
        val h=PreviewHarness();var settings=NeutralHapticSettings();val pulses=mutableListOf<HapticPulseSpec?>()
        h.preview.request { pulses.add(settings.pulse(adjustable)) }
        settings=NeutralHapticSettings(intensity=HapticIntensity.STRONG,durationMs=25)
        h.preview.request { pulses.add(settings.pulse(adjustable)) }
        h.tasks.forEach { it.run() }
        assertEquals(listOf(HapticPulseSpec(25,224)),pulses)
    }
}
