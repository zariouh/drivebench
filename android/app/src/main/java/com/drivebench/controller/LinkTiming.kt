package com.drivebench.controller

/** Bounded summaries only: no per-frame log, sockets, addresses, credentials or clock-domain mixing. */
class LinkTiming {
    private val gate=Any()
    private var lastWake=0L;private var lastFeedback=0L
    private var wakeGap=0L;private var maxWake=0L;private var sendCost=0L;private var maxSend=0L
    private var feedbackGap=0L;private var maxFeedback=0L;private var uiAge=0L
    private var roundTrip=-1L;private var pcResidence=-1L;private var sent=0L;private var received=0L
    private var disabled=DisabledReason.NONE;private var generation=0L
    private val pauses=ArrayDeque<String>()
    fun beginArm()=synchronized(gate) { maxWake=0;maxSend=0;maxFeedback=0 }
    fun wake(now: Long, snapshot: PhoneSnapshot)=synchronized(gate) {
        if(lastWake>0) { wakeGap=(now-lastWake).coerceAtLeast(0);maxWake=maxOf(maxWake,wakeGap) }
        lastWake=now;uiAge=if(snapshot.producedUs>0) (now-snapshot.producedUs).coerceAtLeast(0) else -1
        disabled=snapshot.disabledReason;generation=snapshot.armGeneration
    }
    fun sent(start: Long, end: Long)=synchronized(gate) {
        sendCost=(end-start).coerceAtLeast(0);maxSend=maxOf(maxSend,sendCost);sent++
    }
    fun feedback(now: Long, echoUs: Long, receivedUs: Long, sentUs: Long)=synchronized(gate) {
        if(lastFeedback>0) { feedbackGap=(now-lastFeedback).coerceAtLeast(0);maxFeedback=maxOf(maxFeedback,feedbackGap) }
        lastFeedback=now;received++
        roundTrip=if(echoUs in 1..now) now-echoUs else -1
        pcResidence=if(sentUs>=receivedUs) sentUs-receivedUs else -1
    }
    fun pause(now: Long, reason: String, phase: DrivePhase, arm: Long, request: Long)=synchronized(gate) {
        if(pauses.size==6) pauses.removeFirst()
        pauses.addLast("${now/1000} ms: ${ConnectionTrace.scrub(reason).take(120)}; phase=$phase arm=$arm request=$request; "+summary(now))
    }
    private fun summary(now: Long=0): String = "wake ${wakeGap/1000}ms max ${maxWake/1000}ms; send ${sendCost/1000}ms max ${maxSend/1000}ms; "+
        "UI-at-wake ${if(uiAge<0) "unknown" else "${uiAge/1000}ms"} gen=$generation disabled=$disabled; feedback age ${if(now>0 && lastFeedback>0) "${(now-lastFeedback).coerceAtLeast(0)/1000}ms" else "unknown"}, gap ${feedbackGap/1000}ms max ${maxFeedback/1000}ms; "+
        "echo elapsed ${if(roundTrip<0) "unknown" else "${roundTrip/1000}ms"}; PC residence ${if(pcResidence<0) "unknown" else "${pcResidence/1000}ms"}; sent=$sent received=$received"
    fun report(now: Long=0): String=synchronized(gate) { "Timing (application processing, not radio-only):\n"+summary(now)+"\n"+pauses.joinToString("\n") { "- $it" }+"\n" }
}
