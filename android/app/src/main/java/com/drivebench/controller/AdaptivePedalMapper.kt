package com.drivebench.controller

import kotlin.math.max
import kotlin.math.pow

/** Immutable touch-only calibration. Legacy steering/gyro pedal travel is independent. */
data class AdaptivePedalSettings(val travelDp: Float = 120f, val crossoverDp: Float = 35f, val exponent: Float = 1f) {
    init {
        require(travelDp.isFinite() && travelDp in 70f..170f)
        require(crossoverDp.isFinite() && crossoverDp in 15f..65f && crossoverDp < travelDp)
        require(exponent.isFinite() && exponent in 1f..2f)
    }
    companion object {
        fun from(travelDp: Float, crossoverDp: Float, exponent: Float) = AdaptivePedalSettings(
            travelDp.takeIf { it.isFinite() }?.coerceIn(70f,170f) ?: 120f,
            crossoverDp.takeIf { it.isFinite() }?.coerceIn(15f,65f) ?: 35f,
            exponent.takeIf { it.isFinite() }?.coerceIn(1f,2f) ?: 1f)
    }
}

data class PedalValues(val throttle: Float = 0f, val brake: Float = 0f)

/** Lab B geometry with a small spatial neutral band. Positive inward is leftwards; positive upward is towards the top.
 * The initial DOWN remains the anchor. No latch, recentering, timer or output history.
 */
object AdaptivePedalMapper {
    // Four dp from one pedal's edge to the other's. No smoothing, timer or held output.
    internal const val neutralHalfWidthDp = 2f
    fun map(inwardDp: Float, upwardDp: Float, settings: AdaptivePedalSettings,
            direction: ThrottleDirection=ThrottleDirection.UP): PedalValues {
        val result = Result()
        mapInto(inwardDp, upwardDp, settings, direction, result)
        return PedalValues(result.throttle, result.brake)
    }

    internal class Result(var throttle: Float = 0f, var brake: Float = 0f)

    internal fun mapInto(inwardDp: Float, upwardDp: Float, settings: AdaptivePedalSettings,
                         direction: ThrottleDirection, result: Result) {
        if (!inwardDp.isFinite() || !upwardDp.isFinite()) {
            result.throttle = 0f
            result.brake = 0f
            return
        }
        val inside=max(0f,inwardDp);val up=max(0f,direction.accelerationDistance(upwardDp))
        val travel=settings.travelDp;val crossover=settings.crossoverDp
        fun curve(value: Float)=value.coerceIn(0f,1f).pow(settings.exponent)
        val throttlePressure=curve((up-5f)/(travel-5f))
        val throttleEnd=crossover-neutralHalfWidthDp
        val brakeStart=crossover+neutralHalfWidthDp
        val releaseStart=max(0f,throttleEnd-25f)
        val blend=((inside-releaseStart)/(throttleEnd-releaseStart)).coerceIn(0f,1f)
        val release=1f-blend*blend*(3f-2f*blend)
        val throttle=(throttlePressure*release).coerceIn(0f,1f)
        val brake=curve((inside-brakeStart)/max(1f,travel-brakeStart))
        result.throttle = throttle
        result.brake = brake
    }
}
