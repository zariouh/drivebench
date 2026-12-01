package com.drivebench.controller

/** Exercises the production sender and gives it a freshly published, neutral cockpit snapshot. */
internal fun SessionCoordinator.activateAt(now: Long, gyro: Boolean = false,
    epoch: Long = view.epoch): Boolean {
    val before = command().id
    plan(PhoneSnapshot(producedUs = now, steeringUs = now, sensorUs = now, gyro = gyro,
        armGeneration = view.armGeneration, disabledReason = DisabledReason.ENGINE_PAUSED,
        recoveryEpoch = epoch, gyroPoseNeutral = gyro), now, lastFeedbackUs)
    return command().name == "arm" && command().id > before
}
