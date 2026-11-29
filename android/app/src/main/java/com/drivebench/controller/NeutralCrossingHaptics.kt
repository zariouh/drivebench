package com.drivebench.controller

/** Input-owner-only observer. Never modifies pedal values, contacts or timestamps. */
class NeutralCrossingHaptics {
    private enum class Side { NONE, THROTTLE, BRAKE }
    private var armed=Side.NONE
    private var calibration: AdaptivePedalSettings?=null
    private var lastPulseMs: Long?=null

    // Haptic rearm only: actual pedals have no extra hysteresis or cooldown.
    fun reset() { armed=Side.NONE;calibration=null }

    fun update(inwardDp: Float, controls: Controls, settings: AdaptivePedalSettings, nowMs: Long): Boolean {
        if(!inwardDp.isFinite() || controls.throttle !in 0f..1f || controls.brake !in 0f..1f ||
            (controls.throttle>0f && controls.brake>0f) || nowMs<0) {
            reset();return false
        }
        if(calibration!=settings) { armed=Side.NONE;calibration=settings }
        val low=settings.crossoverDp-AdaptivePedalMapper.neutralHalfWidthDp
        val high=settings.crossoverDp+AdaptivePedalMapper.neutralHalfWidthDp
        // Include a fast sample that crosses the entire band: one notch, not a missed one.
        val crossed=when(armed) {
            Side.THROTTLE->inwardDp>=low
            Side.BRAKE->inwardDp<=high
            Side.NONE->false
        }
        if(crossed) armed=Side.NONE
        if(controls.throttle>0f && inwardDp<=low-REARM_DP) armed=Side.THROTTLE
        else if(controls.brake>0f && inwardDp>=high+REARM_DP) armed=Side.BRAKE
        // Coast or float rounding can yield zero before the geometric crossover.
        // Remember the last active side until crossing; lifecycle reset still disarms.
        if(!crossed) return false
        val last=lastPulseMs
        // Suppressed edges are consumed, never delayed until the thumb is stationary.
        if(last!=null && (nowMs<last || nowMs-last<COOLDOWN_MS)) return false
        lastPulseMs=nowMs
        return true
    }
    companion object {
        const val REARM_DP=1f
        const val COOLDOWN_MS=60L
    }
}

/** Read-only lifecycle bridge, shared by real touch dispatch and JVM event tests. */
class NeutralPedalHaptics(private val pulse: () -> Unit, private val invalidate: () -> Unit) {
    private val notch=NeutralCrossingHaptics()
    private var contact: Contact?=null
    var enabled=true
        set(value) {
            if(field==value) return
            field=value;reset()
        }
    fun synchronize(engine: ControlEngine, available: Boolean): Contact? {
        val current=if(enabled && available && engine.mode==DrivingMode.TOUCH && !engine.paused)
            engine.contacts.firstOrNull { it.role==Role.PEDALS } else null
        // Identity also detects ID reuse or a new stream without an intervening UP.
        if(current !== contact) { notch.reset();invalidate();contact=current }
        return current
    }
    fun position(engine: ControlEngine, controls: Controls, available: Boolean, nowMs: Long) {
        val pedal=synchronize(engine,available) ?: return
        if(notch.update(pedal.originX-pedal.x,controls,engine.pedalSettings,nowMs)) pulse()
    }
    fun reset() { contact=null;notch.reset();invalidate() }
}
