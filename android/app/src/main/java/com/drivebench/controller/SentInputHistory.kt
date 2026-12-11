package com.drivebench.controller

/** Owned by the coordinator gate. These entries never retain sender-owned plans. */
internal class SentInputHistory {
    class Entry {
        var sequence = 0L
        var sentUs = 0L
        var epoch = 0L
        var armed = false
        var stop = false
        var suspend = false
        var physicalNeutralEligible = false
        var postureProof = false
        var postureBoundary = 0L
        var withoutInput = false
    }

    private val records = Array(128) { Entry() }
    private var next = 0
    private var count = 0
    private var highestRegistered = Long.MIN_VALUE

    fun register(sequence: Long, plan: SendPlan, sentUs: Long) {
        // The real sender increments its sequence. Retain the previous map's replacement
        // semantics if an existing sequence is registered again, without changing eviction order.
        val current = if (count > 0 && sequence <= highestRegistered)
            find(sequence) else null
        val entry = current ?: records[next].also {
            next = (next + 1) % records.size
            if (count < records.size) count++
        }
        highestRegistered = maxOf(highestRegistered, sequence)
        entry.sequence = sequence
        entry.sentUs = sentUs
        entry.epoch = plan.epoch
        entry.armed = plan.armed
        entry.stop = plan.stop
        entry.suspend = plan.suspend
        entry.physicalNeutralEligible = plan.physicalNeutralEligible
        entry.postureProof = plan.postureProof
        entry.postureBoundary = plan.postureBoundary
        entry.withoutInput = plan.withoutInput
    }

    fun find(sequence: Long): Entry? {
        var index = next
        repeat(count) {
            index = if (index == 0) records.lastIndex else index - 1
            val entry = records[index]
            if (entry.sequence == sequence) return entry
        }
        return null
    }

    fun clear() {
        count = 0
        next = 0
        highestRegistered = Long.MIN_VALUE
    }
}
