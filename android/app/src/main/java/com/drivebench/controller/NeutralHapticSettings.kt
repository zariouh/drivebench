package com.drivebench.controller

enum class HapticIntensity(val amplitude: Int) { LIGHT(48), MEDIUM(128), STRONG(224) }

data class HapticCapabilities(val ready: Boolean=false, val available: Boolean=false, val amplitudeControl: Boolean=false)
data class HapticPulseSpec(val durationMs: Int, val amplitude: Int)

/** Local output preferences only. Never used by the pedal mapper or input publisher. */
data class NeutralHapticSettings(val enabled: Boolean=true, val intensity: HapticIntensity=HapticIntensity.LIGHT,
                                 val durationMs: Int=15) {
    fun normalized()=copy(durationMs=((durationMs.coerceIn(MIN_DURATION_MS,MAX_DURATION_MS)+2)/STEP_MS)*STEP_MS)
    fun pulse(capabilities: HapticCapabilities): HapticPulseSpec? {
        if(!enabled || !capabilities.available) return null
        return HapticPulseSpec(normalized().durationMs,if(capabilities.amplitudeControl) intensity.amplitude else DEFAULT_AMPLITUDE)
    }
    fun preferenceValues(): Map<String,Any> = normalized().let {
        mapOf(ENABLED_KEY to it.enabled,INTENSITY_KEY to it.intensity.name,DURATION_KEY to it.durationMs)
    }
    companion object {
        // Preserve the existing enabled preference during upgrade from 0.3.12/0.3.13.
        const val ENABLED_KEY="pedal_vibration_enabled"
        const val INTENSITY_KEY="neutral_haptic_intensity"
        const val DURATION_KEY="neutral_haptic_duration_ms"
        const val MIN_DURATION_MS=10
        const val MAX_DURATION_MS=30
        const val STEP_MS=5
        const val DEFAULT_AMPLITUDE=-1 // VibrationEffect.DEFAULT_AMPLITUDE, without an Android dependency.
        fun fromPreferences(values: Map<String,*>)=NeutralHapticSettings(
            enabled=values[ENABLED_KEY] as? Boolean ?: true,
            intensity=HapticIntensity.entries.firstOrNull { it.name==values[INTENSITY_KEY] } ?: HapticIntensity.LIGHT,
            durationMs=values[DURATION_KEY] as? Int ?: 15).normalized()
    }
}

/** UI-owner-only debounce for settings previews; never delays actual pedal pulses. */
class HapticSettingsPreview(private val post: (Runnable,Long) -> Boolean,private val remove: (Runnable) -> Unit) {
    private var pending: Runnable?=null
    fun request(pulse: () -> Unit) {
        cancel()
        val task=object : Runnable {
            override fun run() { if(pending===this) { pending=null;pulse() } }
        }
        pending=task
        if(!post(task,PREVIEW_DELAY_MS)) pending=null
    }
    fun cancel() { pending?.let(remove);pending=null }
    companion object { const val PREVIEW_DELAY_MS=60L }
}
