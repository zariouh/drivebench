package com.drivebench.controller

enum class DrivePhase { PAUSED, STOP_PENDING, ARM_PENDING, DRIVING, RECOVERING }
val DrivePhase.hasIntent get()=this==DrivePhase.ARM_PENDING || this==DrivePhase.DRIVING || this==DrivePhase.RECOVERING
private val PauseCause.recoverable get()=this==PauseCause.UI_DELAY || this==PauseCause.GYRO_DELAY
data class LinkCommand(val id: Long = 0, val name: String = "none", val gyro: Boolean = false)
data class ControlAck(val armed: Boolean, val ready: Boolean, val sync: Boolean, val epoch: Long,
    val command: Long, val reason: String, val real: Boolean, val recovering: Boolean = false, val recoveries: Long = 0)
data class SendPlan(val epoch: Long, val armed: Boolean, val stop: Boolean,
    val disconnect: String? = null, val suspend: Boolean = false, val phase: DrivePhase? = null,
    val withoutInput: Boolean = false, val buttonInteractive: Boolean = false, val startTapUs: Long = 0) {
    internal var freshness: FreshnessDecision? = null
}

/** Serializes intent and authenticated PC state. No socket/UI work under this lock. */
class SessionCoordinator(private val pauses: PauseHistory, private val timing: LinkTiming = LinkTiming()) {
    companion object {
        const val SOURCE_HOLD_US=200_000L
        const val RECOVERY_WINDOW_US=1_000_000L
        const val RECOVERY_POLICY="fresh-progress-v1"
    }
    private val gate=Any()
    private data class Publication(val view: LinkView, val evidence: ResumeEvidence, val pauseReason: String?)
    private var pauseReason = pauses.reason
    @Volatile private var publication=Publication(LinkView(), ResumeEvidence(), pauseReason)
    val view get()=publication.view
    internal val lastFeedbackUs get()=publication.evidence.feedbackUs
    private var command=LinkCommand()
    private var lastAck=0L
    private var lastRecoveries=0L
    private var closed=false
    private var interactive = true
    private val startTap = StartTap()
    private fun startEligible() = interactive && view.connected && view.ready && view.sync &&
        (view.phase == DrivePhase.DRIVING && view.armed || view.phase == DrivePhase.PAUSED && view.releaseConfirmed)

    internal fun tapStart(now: Long): Boolean = synchronized(gate) {
        !closed && startEligible() && startTap.tap(now, view.epoch)
    }
    internal fun canTapStart() = synchronized(gate) { !closed && startEligible() }
    private var interactiveSince = 0L
    private var lifecycleStop = false
    private var cleanStopEpoch: Long? = null
    private var restoreEpoch: Long? = null
    private var automaticArm = false
    private var pendingSince=0L
    private var requestedEpoch=0L
    private var grantedSince=0L
    private var recoverySince=0L
    private var challengeObserved=0L
    private var recoveryBaseEpoch=0L
    private var pcRecovering=false
    private var neutralAt=0L;private var neutralEpoch=0L;private var lastEcho=0L
    private var neutralCheckedUs=0L
    private var pausedProofExpirations=0L
    private var lastProofExpiryUs=0L
    private var lastExpiredProofAgeUs=0L
    private var feedbackReceivedUs=0L
    private data class SentInput(val plan: SendPlan, val sentUs: Long)
    private val sentPlans=LinkedHashMap<Long,SentInput>()
    internal var flight: FlightRecorder? = null
    internal var hud: HudTransitionRecorder? = null
    internal var resumeAvailabilityChanged: (() -> Unit)? = null
    private var feedbackSequence = 0L
    private var echoedSequence = 0L
    private var echoedSentUs = 0L
    private var echoedEpoch = 0L
    private var socketReceiptUs = 0L
    private var pcGeneratedUs = 0L
    private var pcSentUs = 0L
    private var feedbackFlags = -1
    private var echoResult = FlightReason.NONE
    private var lastHudBlock: ResumeBlock? = null
    private var lastHudProof = false
    private var lastHudFresh = false
    internal var freshnessClock: (() -> Long)? = null
    private var freshnessDecision: FreshnessDecision? = null
    internal var senderFreshness: FreshnessDecision? = null
        private set
    internal var flightSession = 0L
    private var proofSequence = 0L
    private var lastEligibility: FlightReason? = null
    private fun eligibility(value: LinkView, at: Long, feedbackUs: Long): FlightReason = when {
        !value.connected -> FlightReason.SESSION_CHANGED
        value.phase == DrivePhase.STOP_PENDING -> FlightReason.RELEASE_NOT_ACKNOWLEDGED
        value.armed || value.phase != DrivePhase.PAUSED -> FlightReason.ACTIVE
        !value.releaseConfirmed -> FlightReason.RELEASE_NOT_ACKNOWLEDGED
        !value.ready || !value.sync -> FlightReason.NOT_READY
        !feedbackFresh(at, feedbackUs) -> FlightReason.FEEDBACK_STALE
        !value.neutralConfirmed && neutralEpoch != value.epoch -> FlightReason.WRONG_EPOCH
        !value.neutralConfirmed && neutralAt > 0 && at - neutralAt > NEUTRAL_PROOF_MAX_AGE_US -> FlightReason.EXPIRED
        !value.neutralConfirmed -> FlightReason.INELIGIBLE
        else -> FlightReason.ACCEPTED
    }
    private fun traceEligibility(next: LinkView, recorder: FlightRecorder) {
        val reason = eligibility(next, neutralCheckedUs, feedbackReceivedUs)
        if (reason == lastEligibility) return
        lastEligibility = reason
        recorder.add(FlightKind.RESUME_ELIGIBILITY, neutralCheckedUs, flightSession, next.epoch,
            proofSequence, a = neutralAt, b = neutralCheckedUs - neutralAt,
            c = neutralCheckedUs - feedbackReceivedUs, d = command.id,
            flags = if (reason == FlightReason.ACCEPTED) 1 else 0, reason = reason)
    }
    fun stage(stage: LinkStage, reason: String)=synchronized(gate) {
        if(!closed) publish(view.copy(stage=stage,reason=reason))
    }
    fun connected(now: Long = 0)=synchronized(gate) {
        if(!closed) publish(LinkView(connected=true,reason="Paired · preparing the controls…",stage=LinkStage.SYNCHRONIZING),
            HudEvent.SESSION_OPEN, now)
    }
    fun command(): LinkCommand=synchronized(gate) { command }
    val acceptedRecoveries get()=synchronized(gate) { lastRecoveries }
    fun canArm(feedbackFresh: Boolean, now: Long)=synchronized(gate) {
        refreshNeutral(now);ConnectionPolicy.canArm(view,feedbackFresh)
    }
    private fun neutralConfirmed(armed: Boolean, epoch: Long, now: Long): Boolean {
        // Callbacks can sample the clock in a different order than they acquire the gate.
        neutralCheckedUs=maxOf(neutralCheckedUs,now)
        return !closed && !armed && neutralEpoch==epoch && neutralAt>0 &&
            neutralCheckedUs-neutralAt in 0..NEUTRAL_PROOF_MAX_AGE_US
    }
    private fun publish(next: LinkView, event: HudEvent = HudEvent.PUBLICATION, now: Long = neutralCheckedUs,
                        overrideBlock: ResumeBlock? = null) {
        val prior=publication
        val previous=prior.view
        if (previous.phase == DrivePhase.RECOVERING && next.phase != DrivePhase.RECOVERING)
            freshnessDecision = null
        val visible=if(previous==next) previous else next
        flight?.let { traceEligibility(visible, it) }
        val old = prior.evidence
        val changed = visible !== previous || pauseReason != prior.pauseReason ||
            neutralAt != old.proofSentUs || feedbackReceivedUs != old.feedbackUs || proofSequence != old.proofSequence ||
            echoedSequence != old.echo || feedbackSequence != old.feedbackSequence || echoResult != old.echoResult ||
            command != old.command || lastAck != old.ack
        if (!changed && event != HudEvent.RESUME && event != HudEvent.STOP) return
        val age=neutralCheckedUs-neutralAt
        if(previous.neutralConfirmed && !next.neutralConfirmed &&
            previous.phase==DrivePhase.PAUSED && next.phase==DrivePhase.PAUSED &&
            next.releaseConfirmed && previous.epoch==next.epoch && !next.armed && age>NEUTRAL_PROOF_MAX_AGE_US) {
            pausedProofExpirations++
            lastProofExpiryUs=neutralCheckedUs
            lastExpiredProofAgeUs=age
            flight?.add(FlightKind.PROOF, neutralCheckedUs, flightSession, next.epoch, proofSequence,
                a=neutralAt, b=age, c=neutralCheckedUs-feedbackReceivedUs,
                reason=FlightReason.EXPIRED, incident=true)
        }
        val current = if (changed) Publication(visible,
            ResumeEvidence(old.revision + 1, neutralAt, neutralEpoch, proofSequence, feedbackReceivedUs,
                feedbackSequence, echoedSequence, echoedSentUs, echoedEpoch, socketReceiptUs, pcGeneratedUs,
                pcSentUs, feedbackFlags, echoResult, command, lastAck),
            pauseReason) else prior
        publication = current
        val at = maxOf(now, neutralCheckedUs, feedbackReceivedUs)
        if (changed) resumeAvailabilityChanged?.let { notify ->
            val before = ConnectionPolicy.canArm(previous, old.feedbackUs > 0)
            val after = ConnectionPolicy.canArm(visible, feedbackReceivedUs > 0)
            // A new proof can restore a button disabled by the UI deadline before a writer published expiry.
            if (before != after || after && old.resumeCutoffUs() <= at && at < current.evidence.resumeCutoffUs()) notify()
        }
        hud?.let { recorder ->
            val fresh = visible.connected && feedbackFresh(at, feedbackReceivedUs)
            val block = resumeBlock(visible, fresh, false, at, current.evidence)
            if (block != lastHudBlock || visible.neutralConfirmed != lastHudProof || fresh != lastHudFresh ||
                event == HudEvent.STOP || event == HudEvent.RESUME ||
                event == HudEvent.SESSION_OPEN || event == HudEvent.SESSION_CLOSE ||
                (event == HudEvent.CONTROL_ACK && (previous.epoch != visible.epoch || old.ack != lastAck ||
                    previous.phase != visible.phase || previous.ready != visible.ready || previous.sync != visible.sync ||
                    previous.releaseConfirmed != visible.releaseConfirmed || previous.armed != visible.armed)) ||
                (event == HudEvent.FEEDBACK && !visible.armed && (old.echoResult != echoResult || old.flags != feedbackFlags))) {
                recorder.publication(event, cockpitConnection(current, at, false, flightSession), overrideBlock ?: block)
            }
            lastHudBlock = block
            lastHudProof = visible.neutralConfirmed
            lastHudFresh = fresh
        }
    }
    private fun refreshNeutral(now: Long, feedbackDelayed: Boolean=view.feedbackDelayed, event: HudEvent = HudEvent.PUBLICATION) {
        val confirmed=neutralConfirmed(view.armed,view.epoch,now)
        val current=view
        publish(if(current.neutralConfirmed==confirmed && current.feedbackDelayed==feedbackDelayed) current
            else current.copy(neutralConfirmed=confirmed,feedbackDelayed=feedbackDelayed), event, now)
    }
    private fun feedbackFresh(at: Long, feedbackUs: Long) =
        feedbackUs>0 && at-feedbackUs in 0..FEEDBACK_MAX_AGE_US
    internal fun cockpitConnection(now: Long, disconnecting: Boolean=false, session: Long=0): CockpitConnection =
        cockpitConnection(publication, now, disconnecting, session)

    private fun cockpitConnection(current: Publication, now: Long, disconnecting: Boolean, session: Long): CockpitConnection {
        val evidence = current.evidence
        val at=maxOf(now,evidence.feedbackUs)
        val visible=if(current.view.neutralConfirmed && at-evidence.proofSentUs>NEUTRAL_PROOF_MAX_AGE_US)
            current.view.copy(neutralConfirmed=false) else current.view
        return CockpitConnection(visible,visible.connected && feedbackFresh(at,evidence.feedbackUs),disconnecting,session,
            at,evidence,current.pauseReason)
    }
    internal fun neutralProofReport()=synchronized(gate) {
        "Paused neutral proof expirations: $pausedProofExpirations" +
            if(pausedProofExpirations==0L) "" else
                " (last at ${lastProofExpiryUs/1000} ms, proof age ${lastExpiredProofAgeUs/1000} ms)"
    }
    fun sending(sequence: Long, plan: SendPlan, sentUs: Long)=synchronized(gate) {
        if(!closed && (interactive || !plan.armed && !plan.buttonInteractive) && plan.epoch==view.epoch && (plan.phase==null || plan.phase==view.phase)) {
            sentPlans[sequence]=SentInput(plan,sentUs)
            if(sentPlans.size>128) sentPlans.remove(sentPlans.keys.first())
            true
        } else false
    }
    fun feedback(echoed: Long, flags: Int, now: Long, feedbackSequence: Long = 0,
                 socketReceiptUs: Long = 0, pcGeneratedUs: Long = 0, pcSentUs: Long = 0)=synchronized(gate) {
        if(closed) return@synchronized
        val previousFeedback = if (flight != null) feedbackReceivedUs else 0L
        feedbackReceivedUs=now
        val input = sentPlans[echoed]
        val sent = input?.plan
        val reason = when {
            input == null || sent == null -> FlightReason.UNKNOWN_ECHO
            echoed <= lastEcho -> FlightReason.DUPLICATE
            sent.epoch != view.epoch -> FlightReason.WRONG_EPOCH
            sent.armed || sent.stop || sent.suspend || sent.withoutInput || flags and 33 != 0 -> FlightReason.INELIGIBLE
            now-input.sentUs !in 0..NEUTRAL_PROOF_MAX_AGE_US -> FlightReason.EXPIRED
            else -> FlightReason.ACCEPTED
        }
        if (input != null && echoed > lastEcho) {
            lastEcho = echoed
            if (reason == FlightReason.ACCEPTED) {
                neutralEpoch = input.plan.epoch; neutralAt = input.sentUs
                proofSequence = echoed
            }
        }
        if (!view.armed || sent?.armed == false) flight?.add(FlightKind.PROOF, now, flightSession, view.epoch,
            echoed, feedbackSequence, a=input?.sentUs ?: 0, b=input?.let { now-it.sentUs } ?: -1,
            c=if(previousFeedback > 0) now-previousFeedback else 0, d=sent?.epoch ?: 0,
            flags=flags, reason=reason)
        this.feedbackSequence = feedbackSequence
        echoedSequence = echoed
        echoedSentUs = input?.sentUs ?: 0
        echoedEpoch = sent?.epoch ?: 0
        this.socketReceiptUs = socketReceiptUs
        this.pcGeneratedUs = pcGeneratedUs
        this.pcSentUs = pcSentUs
        feedbackFlags = flags
        echoResult = reason
        refreshNeutral(now, event = HudEvent.FEEDBACK)
    }
    internal fun arm(gyro: Boolean, now: Long, expectedEpoch: Long? = null): Boolean=synchronized(gate) {
        val at=maxOf(now,neutralCheckedUs,feedbackReceivedUs,freshnessClock?.invoke() ?: now)
        if (expectedEpoch != null && view.epoch != expectedEpoch) {
            hud?.publication(HudEvent.RESUME, cockpitConnection(at, session = flightSession), ResumeBlock.RENDER_EPOCH_CHANGED)
            return@synchronized false
        }
        armLocked(gyro,feedbackFresh(at,feedbackReceivedUs),at)
    }
    fun arm(gyro: Boolean, feedbackFresh: Boolean, now: Long): Boolean=synchronized(gate) {
        armLocked(gyro,feedbackFresh,now)
    }
    private fun armLocked(gyro: Boolean, feedbackFresh: Boolean, now: Long): Boolean {
        if(closed || !interactive) return false
        val confirmed=neutralConfirmed(view.armed,view.epoch,now)
        val candidate=if(view.neutralConfirmed==confirmed) view else view.copy(neutralConfirmed=confirmed)
        if(!ConnectionPolicy.canArm(candidate,feedbackFresh)) {
            flight?.add(FlightKind.RESUME_REQUEST, now, flightSession, candidate.epoch, proofSequence,
                a=neutralAt, b=now-neutralAt, c=now-feedbackReceivedUs, d=command.id,
                reason=eligibility(candidate, maxOf(now,neutralCheckedUs), feedbackReceivedUs))
            publish(candidate, HudEvent.RESUME, now)
            return false
        }
        restoreEpoch = null
        command=LinkCommand(command.id+1,"arm",gyro);requestedEpoch=view.epoch;pendingSince=now
        flight?.add(FlightKind.RESUME_REQUEST, now, flightSession, view.epoch, proofSequence,
            a=neutralAt, b=now-neutralAt, c=now-feedbackReceivedUs, d=command.id, reason=FlightReason.ACCEPTED)
        pauses.resume();pauseReason=null;timing.beginArm();pcRecovering=false
        publish(candidate.copy(phase=DrivePhase.ARM_PENDING,releaseConfirmed=false,reason="Arming · keep controls neutral"),
            HudEvent.RESUME, now, ResumeBlock.NONE)
        return true
    }
    internal fun setInteractive(available: Boolean, now: Long) = synchronized(gate) {
        if (closed || interactive == available) return@synchronized
        interactive = available
        if (!available) startTap.cancel()
        if (available) interactiveSince = now
        else if (view.phase == DrivePhase.DRIVING) pauseForLifecycle(now)
    }

    private fun pauseForLifecycle(now: Long) {
        lifecycleStop = true
        cleanStopEpoch = view.epoch
        command = LinkCommand(command.id + 1, "stop")
        pendingSince = now
        pauses.transient("Interactive controls suspended", now)
        publish(view.copy(phase = DrivePhase.STOP_PENDING, releaseConfirmed = false,
            reason = "Suspending controls · waiting for PC acknowledgement"), HudEvent.STOP, now)
    }

    private fun restoreWhenReady(snapshot: PhoneSnapshot, now: Long) {
        if (!interactive || restoreEpoch != view.epoch || view.phase != DrivePhase.PAUSED ||
            neutralAt <= interactiveSince || snapshot.producedUs <= interactiveSince ||
            now - snapshot.producedUs !in 0..50_000 || now - snapshot.steeringUs !in 0..50_000 ||
            (snapshot.disabledReason != DisabledReason.NONE && snapshot.disabledReason != DisabledReason.ENGINE_PAUSED) ||
            (snapshot.gyro && (!snapshot.sensorReady || now - snapshot.sensorUs !in 0..50_000))) return
        val candidate = view.copy(neutralConfirmed = neutralConfirmed(view.armed, view.epoch, now))
        val fresh = feedbackFresh(now, feedbackReceivedUs)
        if (ConnectionPolicy.canArm(candidate, fresh) && armLocked(snapshot.gyro, fresh, now)) automaticArm = true
    }

    fun stop(cause: PauseCause, now: Long, detail: String="")=synchronized(gate) {
        if(closed) return@synchronized
        startTap.cancel()
        val cancellingRestoration = lifecycleStop || restoreEpoch != null
        restoreEpoch = null
        cleanStopEpoch = null
        lifecycleStop = false
        automaticArm = false
        if(view.phase.hasIntent || view.armed || cancellingRestoration)
            capture(cause.message,now,detail)
        if(command.name!="stop" || view.phase!=DrivePhase.STOP_PENDING) {
            command=LinkCommand(command.id+1,"stop");pendingSince=now
        }
        pcRecovering=false
        flight?.add(FlightKind.PAUSE, now, flightSession, view.epoch, a=cause.ordinal.toLong(),
            d=command.id, reason=FlightReason.STOP)
        publish(view.copy(phase=DrivePhase.STOP_PENDING,releaseConfirmed=false,reason="Releasing controls · waiting for PC acknowledgement"),
            HudEvent.STOP, now)
    }
    internal fun suspendStaleTouch(now: Long, snapshot: PhoneSnapshot): FreshnessDecision? = synchronized(gate) {
        suspendLocked(PauseCause.UI_DELAY, now, "", FreshnessReason.TOUCH_EVENT_AGE, snapshot)
    }
    private fun suspendLocked(cause: PauseCause, now: Long, detail: String, reason: FreshnessReason,
                              snapshot: PhoneSnapshot): FreshnessDecision? {
        if(closed || view.phase!=DrivePhase.DRIVING) return null
        startTap.cancel()
        val detectedAt = freshnessClock?.invoke() ?: 0
        val before = view
        recoverySince=now;recoveryBaseEpoch=view.epoch;challengeObserved=0;pcRecovering=false
        pauses.transient(cause.message,now,detail);timing.pause(now,"Temporary neutral: "+cause.message,view.phase,view.armGeneration,command.id)
        command=LinkCommand(command.id+1,"suspend",command.gyro)
        flight?.add(FlightKind.RECOVERY, now, flightSession, view.epoch, a=cause.ordinal.toLong(),
            d=command.id, reason=FlightReason.SUSPEND, incident=true)
        publish(view.copy(phase=DrivePhase.RECOVERING,releaseConfirmed=false,reason="Recovering · output neutral"))
        return if (detectedAt == 0L) null else FreshnessDecision(
            reason, now, detectedAt, before.epoch, before.armGeneration, command.id, grantedSince,
            snapshot.copy(contactResets = emptyList(), latencyStamp = null)
        ).also { freshnessDecision = it }
    }
    fun ack(ack: ControlAck, now: Long)=synchronized(gate) {
        if(closed) return@synchronized
        require(ack.epoch in 1..0xffff_ffffL && ack.epoch>=view.epoch)
        require(ack.command in lastAck..command.id)
        require(!(ack.armed && ack.recovering) && ack.recoveries in lastRecoveries..Int.MAX_VALUE.toLong())
        if (restoreEpoch != null && (ack.epoch != restoreEpoch || !ack.sync || ack.armed || ack.recovering))
            restoreEpoch = null
        val progressed=ack.recoveries>lastRecoveries
        lastAck=ack.command
        var phase=view.phase;var confirmed=false;var generation=view.armGeneration
        when(phase) {
            DrivePhase.STOP_PENDING -> if(!ack.armed && !ack.recovering && ack.command>=command.id) {
                // A clean TLS Stop advances the epoch exactly once. An intervening
                // Receiver Stop, recovery challenge or fault invalidates restoration.
                if (lifecycleStop && ack.sync && !progressed && cleanStopEpoch?.plus(1) == ack.epoch)
                    restoreEpoch = ack.epoch
                lifecycleStop = false
                cleanStopEpoch = null
                phase=DrivePhase.PAUSED;confirmed=true
            } else if (lifecycleStop && (ack.epoch != cleanStopEpoch || !ack.sync || ack.recovering || progressed)) {
                cleanStopEpoch = null
            }
            DrivePhase.ARM_PENDING -> if (automaticArm && (!ack.sync || ack.recovering ||
                    (ack.command == command.id && ack.epoch != requestedEpoch + 1) ||
                    (ack.command < command.id && ack.epoch != requestedEpoch))) {
                automaticArm = false
                capture("PC state changed during automatic Resume · tap Resume", now)
                if (ack.armed || ack.recovering || ack.command < command.id) {
                    command = LinkCommand(command.id + 1, "stop")
                    pendingSince = now
                    phase = DrivePhase.STOP_PENDING
                } else {
                    phase = DrivePhase.PAUSED
                    confirmed = true
                }
            } else if(ack.command>=command.id) {
                automaticArm = false
                if(ack.armed || ack.recovering) {
                    require(ack.epoch>requestedEpoch)
                    generation++;grantedSince=now
                    if(ack.recovering) {
                        phase=DrivePhase.RECOVERING;recoverySince=now;recoveryBaseEpoch=requestedEpoch
                        challengeObserved=now;pcRecovering=true
                        pauses.transient("PC: "+ack.reason,now);timing.pause(now,"Temporary neutral: "+ack.reason,view.phase,view.armGeneration,command.id)
                    } else phase=DrivePhase.DRIVING
                } else {
                    capture("PC: "+ack.reason,now);phase=DrivePhase.PAUSED;confirmed=true
                }
            }
            DrivePhase.DRIVING -> when {
                ack.recovering -> {
                    require(ack.epoch>view.epoch)
                    recoverySince=now;recoveryBaseEpoch=view.epoch;challengeObserved=now;pcRecovering=true
                    pauses.transient("PC: "+ack.reason,now);timing.pause(now,"Temporary neutral: "+ack.reason,view.phase,view.armGeneration,command.id)
                    phase=DrivePhase.RECOVERING
                }
                !ack.armed -> { capture("PC: "+ack.reason,now);phase=DrivePhase.PAUSED;confirmed=true }
                else -> require(ack.epoch==view.epoch || (progressed && ack.epoch>view.epoch))
            }
            DrivePhase.RECOVERING -> {
                if(ack.recovering && ack.epoch>recoveryBaseEpoch) {
                    // The PC can recover and suspend again between two observed ACKs.
                    // Only a completed fresh-source admission is progress.
                    if(progressed) { require(ack.epoch>view.epoch); recoverySince=now }
                    if(!pcRecovering || ack.epoch!=view.epoch) challengeObserved=now
                    pcRecovering=true
                } else if(ack.command>=command.id) {
                    if(ack.armed && pcRecovering && progressed && ack.epoch>recoveryBaseEpoch) {
                        phase=DrivePhase.DRIVING;pcRecovering=false;pauses.recovered(now)
                    } else if(!ack.armed) {
                        capture("PC: "+ack.reason,now);phase=DrivePhase.PAUSED;confirmed=true;pcRecovering=false
                    }
                }
            }
            DrivePhase.PAUSED -> if(!ack.armed && !ack.recovering) confirmed=ack.command>=command.id
        }
        // Stop/background/cancel wins even against a late recovery grant.
        if(phase==DrivePhase.PAUSED && (ack.armed || ack.recovering)) {
            command=LinkCommand(command.id+1,"stop");pendingSince=now;phase=DrivePhase.STOP_PENDING
        }
        val reason=when(phase) {
            DrivePhase.ARM_PENDING -> "Arming · waiting for PC acknowledgement"
            DrivePhase.STOP_PENDING -> "Releasing controls · waiting for PC acknowledgement"
            DrivePhase.RECOVERING -> "Recovering · output neutral"
            else -> ack.reason
        }
        if (ack.epoch != view.epoch || phase == DrivePhase.RECOVERING) startTap.cancel()
        val next=LinkView(true,ack.armed,ack.ready,ack.sync,ack.epoch,generation,reason,ack.real,
            if(phase==DrivePhase.DRIVING) LinkStage.DRIVING else if(ack.ready && ack.sync) LinkStage.READY else LinkStage.SYNCHRONIZING,
            phase,confirmed,neutralConfirmed(ack.armed,ack.epoch,now),view.feedbackDelayed)
        lastRecoveries=ack.recoveries
        flight?.add(FlightKind.CONTROL, now, flightSession, ack.epoch, a=ack.command,
            b=phase.ordinal.toLong(), c=generation, d=ack.recoveries,
            flags=(if(ack.armed) 1 else 0) or (if(ack.recovering) 2 else 0) or
                (if(ack.sync) 4 else 0) or (if(ack.ready) 8 else 0) or (if(confirmed) 16 else 0),
            reason=if(progressed) FlightReason.RECOVERED else FlightReason.ACCEPTED)
        publish(next, HudEvent.CONTROL_ACK, now)
        if (!interactive && phase == DrivePhase.DRIVING) pauseForLifecycle(now)
    }
    fun plan(snapshot: PhoneSnapshot, now: Long, feedbackUs: Long): SendPlan?=synchronized(gate) {
        senderFreshness = null
        if(closed || !view.connected) return@synchronized null
        if((view.phase==DrivePhase.STOP_PENDING || view.phase==DrivePhase.ARM_PENDING) && now-pendingSince>2_000_000) {
            refreshNeutral(now)
            capture("PC control acknowledgement timed out",now)
            return@synchronized SendPlan(view.epoch,false,true,"PC control acknowledgement timed out · Reconnect, then Resume")
        }
        val delayed=SenderHealth.feedbackDelayed(now,feedbackUs)
        refreshNeutral(now,delayed)
        restoreWhenReady(snapshot, now)
        if (lifecycleStop || (!interactive && view.phase != DrivePhase.RECOVERING)) {
            // The TLS Stop is the sole epoch change for a lifecycle pause. Keep
            // the UDP cadence with neutral packets that carry no fresh input.
            return@synchronized SendPlan(view.epoch, false, view.phase == DrivePhase.STOP_PENDING && !lifecycleStop,
                phase = view.phase, withoutInput = true)
        }
        if (view.phase == DrivePhase.RECOVERING && (!interactive || snapshot.producedUs <= interactiveSince)) {
            if (now - recoverySince >= RECOVERY_WINDOW_US) stop(PauseCause.RECOVERY_TIMEOUT, now)
            else return@synchronized SendPlan(view.epoch, false, false, suspend = true, phase = view.phase, withoutInput = true)
        }
        val health=SenderHealth.interruption(snapshot,now,feedbackUs)
        if(view.phase==DrivePhase.DRIVING || view.phase==DrivePhase.RECOVERING) {
            // Lifecycle disable takes precedence over stale UI/feedback classification.
            if(health!=null && !health.recoverable)
                stop(health,now,SenderHealth.detail(health,snapshot,now,feedbackUs))
            else if(view.phase==DrivePhase.DRIVING) {
                if(snapshot.armGeneration!=view.armGeneration) {
                    if(now-grantedSince<=50_000) return@synchronized null
                    senderFreshness = suspendLocked(PauseCause.UI_DELAY, now, "fresh control generation not published in 50 ms",
                        FreshnessReason.ARM_GENERATION, snapshot)
                } else if(health!=null) {
                    val reason = if (health == PauseCause.UI_DELAY) FreshnessReason.SNAPSHOT_AGE else FreshnessReason.GYRO_SAMPLE
                    senderFreshness = suspendLocked(health, now, SenderHealth.detail(health,snapshot,now,feedbackUs), reason, snapshot)
                }
            }
        }
        if(view.phase==DrivePhase.RECOVERING) {
            if(now-recoverySince>=RECOVERY_WINDOW_US) stop(PauseCause.RECOVERY_TIMEOUT,now)
            else {
                // Only the input owner can publish the new epoch. Never relabel a cached snapshot here.
                val fresh=pcRecovering && health==null && snapshot.armGeneration==view.armGeneration &&
                    snapshot.recoveryEpoch==view.epoch && snapshot.producedUs>challengeObserved
                return@synchronized SendPlan(view.epoch,fresh,false,suspend=!fresh,phase=view.phase).also {
                    if (!fresh) it.freshness = freshnessDecision?.takeIf { decision -> decision.command == command.id }
                }
            }
        }
        val active=view.phase==DrivePhase.DRIVING && view.armed
        val buttonInteractive = interactive && (active || view.phase == DrivePhase.PAUSED && view.releaseConfirmed) &&
            snapshot.producedUs > interactiveSince && now - snapshot.producedUs in 0..50_000
        if (!buttonInteractive || !startEligible()) startTap.cancel()
        SendPlan(view.epoch,active,view.phase==DrivePhase.STOP_PENDING,phase=view.phase,
            buttonInteractive = buttonInteractive, startTapUs = startTap.current(now, view.epoch))
    }
    fun close(now: Long = 0)=synchronized(gate) {
        closed=true;sentPlans.clear();pcRecovering=false
        startTap.cancel()
        restoreEpoch = null; cleanStopEpoch = null; lifecycleStop = false; automaticArm = false
        publish(view.copy(connected=false,armed=false,phase=DrivePhase.PAUSED,releaseConfirmed=false,neutralConfirmed=false),
            HudEvent.SESSION_CLOSE, now)
    }
    private fun capture(message: String, now: Long, detail: String="") {
        if(pauses.capture(message,now,detail)) timing.pause(now,message,view.phase,view.armGeneration,command.id)
        pauseReason = pauses.reason
    }
}
