package com.drivebench.controller

enum class DrivePhase { PAUSED, STOP_PENDING, ARM_PENDING, DRIVING, RECOVERING }
private val PauseCause.recoverable get()=this==PauseCause.UI_DELAY || this==PauseCause.GYRO_DELAY
data class LinkCommand(val id: Long = 0, val name: String = "none", val gyro: Boolean = false)
data class ControlAck(val armed: Boolean, val ready: Boolean, val sync: Boolean, val epoch: Long,
    val command: Long, val reason: String, val real: Boolean, val recovering: Boolean = false, val recoveries: Long = 0, val terminal: Boolean = false, val postureSuspended: Boolean = false)
class SendPlan(epoch: Long, armed: Boolean, stop: Boolean,
    disconnect: String? = null, suspend: Boolean = false, phase: DrivePhase? = null,
    withoutInput: Boolean = false, buttonInteractive: Boolean = false, gameTapUs: Long = 0) {
    var epoch = epoch
        private set
    var armed = armed
        private set
    var stop = stop
        private set
    var disconnect = disconnect
        private set
    var suspend = suspend
        private set
    var phase = phase
        private set
    var withoutInput = withoutInput
        private set
    var buttonInteractive = buttonInteractive
        private set
    var gameTapUs = gameTapUs
        private set
    internal val digitalStorage = LanWire.DigitalFields()
    internal var movementAuthority: Any? = null
    internal var digitalRevision = 0L
    internal var extended = false
    internal var reencode = false
    internal var freshness: FreshnessDecision? = null
    internal var physicalNeutralEligible = true
    internal var postureProof = false
    internal var postureBoundary = 0L

    // The sender exclusively owns this scratch object. Sending copies proof fields into the history.
    internal fun reset(epoch: Long, armed: Boolean, stop: Boolean, disconnect: String? = null,
                       suspend: Boolean = false, phase: DrivePhase? = null, withoutInput: Boolean = false,
                       buttonInteractive: Boolean = false, gameTapUs: Long = 0): SendPlan {
        this.epoch = epoch
        this.armed = armed
        this.stop = stop
        this.disconnect = disconnect
        this.suspend = suspend
        this.phase = phase
        this.withoutInput = withoutInput
        this.buttonInteractive = buttonInteractive
        this.gameTapUs = gameTapUs
        movementAuthority = null
        extended = false
        reencode = false
        freshness = null
        physicalNeutralEligible = true
        postureProof = false
        postureBoundary = 0
        return this
    }
}

/** Serializes intent and authenticated PC state. No socket/UI work under this lock. */
class SessionCoordinator(private val pauses: PauseHistory, private val timing: LinkTiming = LinkTiming(),
                         private val digitalClock: java.util.function.LongSupplier? = null) {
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
    internal fun terminalFailure() = synchronized(gate) { terminalReason }
    internal val lastFeedbackUs get()=publication.evidence.feedbackUs
    private var command=LinkCommand()
    private var lastAck=0L
    private var lastRecoveries=0L
    private var closed=false
    private var interactive = true
    private val gameTap = GameButtonTap()
    internal var changeWake: ChangeWake? = null
    private var digital: DigitalInput? = null

    private fun cancelButtons(now: Long) {
        gameTap.cancel()
        digital?.cancelAll(now)
    }

    internal fun useDigital(enabled: Boolean, now: Long) = synchronized(gate) {
        if (enabled && digital == null) digital = DigitalInput(changeWake)
        digital?.enable(enabled, now)
    }

    // The input owner retires movement and Truck controls in the same critical
    // section as send commitment. Identity cannot wrap or alias a live old plan.
    internal fun withdrawForModal(now: Long) = synchronized(gate) {
        val current = publication
        publication = current.copy(view = current.view.copy(movementAuthority = Any()))
        digital?.cancelAll(now)
    }

    internal fun changeTruckPage(now: Long) = synchronized(gate) {
        if (digitalEligible()) digital?.changePage(now) else digital?.cancelAll(now)
    }

    internal fun cancelDigital(now: Long, key: XboxKey? = null) = synchronized(gate) {
        if (key == null) digital?.cancelAll(now) else digital?.withdraw(key)
    }

    private fun digitalEligible() = !closed && terminalReason == null && !disconnecting &&
        view.phase == DrivePhase.DRIVING && view.armed && gameButtonEligible()

    internal fun publishDigital(snapshot: PhoneSnapshot) = synchronized(gate) {
        if (digitalEligible() && snapshot.enabled && snapshot.armGeneration == view.armGeneration &&
            snapshot.recoveryEpoch == view.epoch) digital?.publish(snapshot.producedUs)
        else digital?.cancelAll(snapshot.producedUs)
    }

    internal fun digitalDown(key: XboxKey, gesture: DigitalGesture, eventUs: Long, now: Long,
                             originUs: Long = eventUs): Long = synchronized(gate) {
        if (digitalEligible()) digital?.down(key, gesture, eventUs, now, originUs) ?: 0L else 0L
    }

    internal fun ownsHandbrake(key: XboxKey, ticket: Long) =
        synchronized(gate) { digitalEligible() && digital?.owns(key, ticket) == true }

    internal fun digitalFinish(key: XboxKey, ticket: Long, eventUs: Long, now: Long, completed: Boolean) =
        synchronized(gate) { digital?.finish(key, ticket, eventUs, now, completed && digitalEligible()) }

    private fun gameButtonEligible() = interactive && view.connected && view.ready && view.sync && !posture &&
        (view.phase == DrivePhase.DRIVING && view.armed || view.phase == DrivePhase.PAUSED && view.releaseConfirmed)

    internal fun tapGameButton(now: Long): Boolean = synchronized(gate) {
        (!closed && terminalReason == null && gameButtonEligible() && gameTap.tap(now, view.epoch)).also { if (it) changeWake?.signal() }
    }
    internal fun canTapGameButton() = synchronized(gate) { !closed && terminalReason == null && gameButtonEligible() }
    private var postureSupported = false
    private var posture = false
    private var postureGrant = false
    private var postureLostAt = 0L
    private var postureReacquiredAt = 0L
    private var postureProofAt = 0L

    private fun clearPosture(now: Long, reason: String) {
        if (posture) pauses.transient("Posture reacquisition invalidated", now, reason)
        posture = false
        postureGrant = false
        postureProofAt = 0L
        postureReacquiredAt = 0L
    }

    internal fun suspendGyroPosture(now: Long) = synchronized(gate) {
        if (closed || terminalReason != null) return@synchronized
        pauses.transient("Gravity reference lost", now)
        if (posture && view.phase != DrivePhase.ARM_PENDING) {
            postureLostAt = now
            postureReacquiredAt = 0L
            postureProofAt = 0L
            return@synchronized
        }
        if (postureSupported && interactive && !disconnecting && view.phase == DrivePhase.DRIVING &&
            view.armed && view.ready && view.sync && command.gyro) {
            clearPosture(now, "new posture suspension")
            posture = true
            postureLostAt = now
            requestedEpoch = view.epoch
            releaseLocked(PauseCause.GYRO_REFERENCE_FLAT.message, now, postureStop = true)
        } else releaseLocked(PauseCause.GYRO_REFERENCE_FLAT.message, now)
    }

    private fun postureSample(snapshot: PhoneSnapshot, now: Long) =
        interactive && !disconnecting && posture && snapshot.gyro && snapshot.sensorReady &&
            snapshot.armGeneration == view.armGeneration && snapshot.recoveryEpoch == view.epoch &&
            snapshot.sensorUs > maxOf(postureLostAt, activationAfter) && now - snapshot.sensorUs in 0..50_000 &&
            snapshot.producedUs > maxOf(postureLostAt, activationAfter) && now - snapshot.producedUs in 0..50_000 &&
            snapshot.disabledReason == DisabledReason.ENGINE_PAUSED && snapshot.controls.brake == 0f &&
            snapshot.controls.throttle == 0f

    private var interactiveSince = 0L
    private var releaseEpochLimit = 0L
    private var activationAfter = 0L
    private var armDenials = 0
    private var disconnecting = false
    private var terminalReason: String? = null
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
    private val sentPlans = SentInputHistory()
    internal var flight: FlightRecorder? = null
    internal var hud: HudTransitionRecorder? = null
    internal var activationAvailabilityChanged: (() -> Unit)? = null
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
    fun connected(now: Long = 0, postureSupported: Boolean = false, movementAuthority: Any? = null)=synchronized(gate) {
        if (!closed) {
            this.postureSupported = postureSupported
            activationAfter = now
            publish(LinkView(connected=true,reason="Paired · preparing the controls…",stage=LinkStage.SYNCHRONIZING,
                movementAuthority = movementAuthority),
                HudEvent.SESSION_OPEN, now)
        }
    }
    fun command(): LinkCommand=synchronized(gate) { command }
    internal fun controlRequest(snapshot: PhoneSnapshot? = null, now: Long = 0) = synchronized(gate) {
        if (view.phase == DrivePhase.ARM_PENDING && command.name == "posture-arm" &&
            snapshot != null && !postureSample(snapshot, now))
            releaseLocked("Fresh gyro posture proof unavailable", now)
        command to requestedEpoch
    }
    val acceptedRecoveries get()=synchronized(gate) { lastRecoveries }
    fun canArm(feedbackFresh: Boolean, now: Long)=synchronized(gate) {
        refreshNeutral(now); terminalReason == null && ConnectionPolicy.canArm(view,feedbackFresh)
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
        if (previous.phase == DrivePhase.RECOVERING && next.phase != DrivePhase.RECOVERING) {
            freshnessDecision = null
        }
        val grant = postureGrant && next.phase == DrivePhase.DRIVING
        val display = if (next.posturePending == posture && next.postureGrant == grant) next
            else next.copy(posturePending = posture, postureGrant = grant)
        val visible=if(previous==display) previous else display
        flight?.let { traceEligibility(visible, it) }
        val old = prior.evidence
        val changed = visible !== previous || pauseReason != prior.pauseReason ||
            neutralAt != old.proofSentUs || feedbackReceivedUs != old.feedbackUs || proofSequence != old.proofSequence ||
            echoedSequence != old.echo || feedbackSequence != old.feedbackSequence || echoResult != old.echoResult ||
            command != old.command || lastAck != old.ack
        if (!changed && event != HudEvent.ARM && event != HudEvent.STOP) return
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
        if (changed) activationAvailabilityChanged?.let { notify ->
            val before = ConnectionPolicy.canArm(previous, old.feedbackUs > 0)
            val after = ConnectionPolicy.canArm(visible, feedbackReceivedUs > 0)
            // Session edges also start or stop the UI owner's fallback publication.
            if (previous.connected != visible.connected || before != after ||
                after && old.activationCutoffUs() <= at && at < current.evidence.activationCutoffUs()) notify()
        }
        hud?.let { recorder ->
            val fresh = visible.connected && feedbackFresh(at, feedbackReceivedUs)
            val block = resumeBlock(visible, fresh, false, at, current.evidence)
            if (block != lastHudBlock || visible.neutralConfirmed != lastHudProof || fresh != lastHudFresh ||
                event == HudEvent.STOP || event == HudEvent.ARM ||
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
    fun sending(sequence: Long, plan: SendPlan, sentUs: Long, commitUs: Long = sentUs)=synchronized(gate) {
        plan.reencode = false
        // Check every encoding attempt before digital validation can touch live input.
        val current = view
        if (plan.armed && plan.movementAuthority !== current.movementAuthority) return@synchronized false
        if (!closed && terminalReason == null && (interactive || !plan.armed && !plan.buttonInteractive) &&
            (!disconnecting || !plan.armed && !plan.buttonInteractive) &&
            (plan.gameTapUs == 0L || plan.gameTapUs == gameTap.current(sentUs, plan.epoch)) &&
            (!plan.postureProof || posture && plan.postureBoundary == postureLostAt) &&
            plan.epoch == current.epoch && (plan.phase == null || plan.phase == current.phase)) {
            if (plan.extended) {
                val input = digital ?: return@synchronized false
                // Sample inside the commitment gate. Waiting to enter it must count
                // toward the private plan's age. LongSupplier avoids boxed ticks.
                val at = if (digitalClock != null) digitalClock.asLong else commitUs
                when (input.validate(plan, at)) {
                    DigitalInput.Decision.DISCARD -> return@synchronized false
                    DigitalInput.Decision.REENCODE -> {
                        plan.reencode = true
                        return@synchronized false
                    }
                    DigitalInput.Decision.COMMIT -> input.committed(plan)
                }
            }
            // Irrevocable handoff to the single sender. Socket I/O stays outside gate.
            sentPlans.register(sequence, plan, sentUs)
            true
        } else false
    }
    fun feedback(echoed: Long, flags: Int, now: Long, feedbackSequence: Long = 0,
                 socketReceiptUs: Long = 0, pcGeneratedUs: Long = 0, pcSentUs: Long = 0, inputSentUs: Long = 0)=synchronized(gate) {
        if(closed) return@synchronized
        val previousFeedback = if (flight != null) feedbackReceivedUs else 0L
        feedbackReceivedUs=now
        val sent = sentPlans.find(echoed)
        val reason = when {
            sent == null -> FlightReason.UNKNOWN_ECHO
            echoed <= lastEcho -> FlightReason.DUPLICATE
            inputSentUs != 0L && inputSentUs != sent.sentUs -> FlightReason.UNKNOWN_ECHO
            sent.epoch != view.epoch -> FlightReason.WRONG_EPOCH
            sent.armed || sent.stop || sent.suspend || (!sent.physicalNeutralEligible && !sent.postureProof) || sent.withoutInput || flags and 33 != 0 -> FlightReason.INELIGIBLE
            now-sent.sentUs !in 0..NEUTRAL_PROOF_MAX_AGE_US -> FlightReason.EXPIRED
            else -> FlightReason.ACCEPTED
        }
        if (sent != null && reason == FlightReason.ACCEPTED) {
            lastEcho = echoed
            if (sent.postureProof) {
                if (posture && sent.postureBoundary == postureLostAt && sent.sentUs > postureLostAt && sent.sentUs > activationAfter) postureProofAt = sent.sentUs
            } else {
                neutralEpoch = sent.epoch; neutralAt = sent.sentUs
                proofSequence = echoed
            }
        }
        if (!view.armed || sent?.armed == false) flight?.add(FlightKind.PROOF, now, flightSession, view.epoch,
            echoed, feedbackSequence, a=sent?.sentUs ?: 0, b=sent?.let { now-it.sentUs } ?: -1,
            c=if(previousFeedback > 0) now-previousFeedback else 0, d=sent?.epoch ?: 0,
            flags=flags, reason=reason)
        this.feedbackSequence = feedbackSequence
        echoedSequence = echoed
        echoedSentUs = sent?.sentUs ?: 0
        echoedEpoch = sent?.epoch ?: 0
        this.socketReceiptUs = socketReceiptUs
        this.pcGeneratedUs = pcGeneratedUs
        this.pcSentUs = pcSentUs
        feedbackFlags = flags
        echoResult = reason
        refreshNeutral(now, event = HudEvent.FEEDBACK)
    }
    private fun activateWhenReady(snapshot: PhoneSnapshot, now: Long) {
        if (posture) {
            if (view.phase != DrivePhase.PAUSED || !view.releaseConfirmed || !postureSample(snapshot, now)) return
            if (postureReacquiredAt == 0L) {
                postureReacquiredAt = snapshot.sensorUs
                pauses.transient("Gravity reference reacquired", now, "angle=${snapshot.gyroAngle} degrees")
            }
            if (!view.ready || !view.sync || !feedbackFresh(now, feedbackReceivedUs) ||
                postureProofAt <= maxOf(activationAfter, postureLostAt) ||
                now - postureProofAt !in 0..NEUTRAL_PROOF_MAX_AGE_US) return
            command = LinkCommand(command.id + 1, "posture-arm", gyro = true)
            requestedEpoch = view.epoch
            pendingSince = now
            cancelButtons(now)
            timing.beginArm()
            pauses.transient("Posture reacquisition requested", now)
            publish(view.copy(phase = DrivePhase.ARM_PENDING, releaseConfirmed = false,
                reason = "Preparing controls · waiting for PC"), HudEvent.ARM, now)
            return
        }
        if (!interactive || disconnecting || view.phase != DrivePhase.PAUSED ||
            neutralAt <= activationAfter || snapshot.producedUs <= activationAfter ||
            snapshot.activationInputBlock(now, view.epoch) != ResumeBlock.NONE ||
            gameTap.current(now, view.epoch) != 0L ||
            !ConnectionPolicy.canArm(view, feedbackFresh(now, feedbackReceivedUs))) return
        cancelButtons(now)
        command = LinkCommand(command.id + 1, "arm", snapshot.gyro)
        requestedEpoch = view.epoch
        pendingSince = now
        flight?.add(FlightKind.RESUME_REQUEST, now, flightSession, view.epoch, proofSequence,
            a=neutralAt, b=now-neutralAt, c=now-feedbackReceivedUs, d=command.id, reason=FlightReason.ACCEPTED)
        pauses.resume(); pauseReason=null; timing.beginArm(); pcRecovering=false
        publish(view.copy(phase=DrivePhase.ARM_PENDING,releaseConfirmed=false,reason="Preparing controls · waiting for PC"),
            HudEvent.ARM, now, ResumeBlock.NONE)
    }

    internal fun setInteractive(available: Boolean, now: Long) = synchronized(gate) {
        if (closed || interactive == available) return@synchronized
        interactive = available
        activationAfter = now
        if (available) interactiveSince = now
        else {
            cancelButtons(now)
            if (posture || view.phase == DrivePhase.DRIVING || view.phase == DrivePhase.ARM_PENDING)
                releaseLocked("Interactive controls suspended", now)
        }
    }

    internal fun release(cause: PauseCause, now: Long) = synchronized(gate) {
        if (!closed && terminalReason == null) releaseLocked(cause.message, now)
    }

    internal fun requestDisconnect(now: Long) = synchronized(gate) {
        disconnecting = true
        releaseLocked("Disconnect requested", now)
    }

    private fun releaseLocked(reason: String, now: Long, postureStop: Boolean = false) {
        cancelButtons(now)
        activationAfter = now
        val cancelPosture = posture && !postureStop
        if (!postureStop) clearPosture(now, reason)
        if (!view.connected || (!cancelPosture && (view.phase == DrivePhase.PAUSED || view.phase == DrivePhase.STOP_PENDING))) return
        // One grant or recovery challenge can be in flight when the release is requested.
        releaseEpochLimit = view.epoch + 2
        command = LinkCommand(command.id + 1, if (postureStop) "posture-stop" else "stop")
        pendingSince = now
        pcRecovering = false
        pauses.transient(reason, now)
        publish(view.copy(phase=DrivePhase.STOP_PENDING,releaseConfirmed=false,
            reason="Releasing controls · waiting for PC acknowledgement"), HudEvent.STOP, now)
    }

    private fun fail(reason: String, now: Long): String {
        terminalReason?.let { return it }
        val failure = "${reason.substringBefore(';').trimEnd('.', ' ')} · Reconnect"
        clearPosture(now, reason)
        terminalReason = failure
        cancelButtons(now)
        capture(reason, now)
        return failure
    }
    internal fun suspendStaleTouch(now: Long, snapshot: PhoneSnapshot): FreshnessDecision? = synchronized(gate) {
        suspendLocked(PauseCause.UI_DELAY, now, "", FreshnessReason.TOUCH_EVENT_AGE, snapshot)
    }
    private fun suspendLocked(cause: PauseCause, now: Long, detail: String, reason: FreshnessReason,
                              snapshot: PhoneSnapshot): FreshnessDecision? {
        if(closed || view.phase!=DrivePhase.DRIVING) return null
        clearPosture(now, cause.message)
        cancelButtons(now)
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
    fun ack(ack: ControlAck, now: Long, snapshot: PhoneSnapshot? = null)=synchronized(gate) {
        if(closed) return@synchronized
        require(ack.epoch in 1..0xffff_ffffL && ack.epoch>=view.epoch)
        require(ack.command in lastAck..command.id)
        require(!(ack.armed && ack.recovering) && ack.recoveries in lastRecoveries..Int.MAX_VALUE.toLong())
        if (terminalReason != null) return@synchronized
        if (ack.terminal) {
            fail(ack.reason, now)
            return@synchronized
        }
        if (view.phase == DrivePhase.ARM_PENDING && command.name == "posture-arm" &&
            ack.command == command.id && ack.armed && snapshot != null && !postureSample(snapshot, now))
            releaseLocked("Fresh gyro posture proof unavailable at acknowledgement", now)
        val progressed=ack.recoveries>lastRecoveries
        lastAck=ack.command
        var phase=view.phase;var confirmed=false;var generation=view.armGeneration
        // A released, unavailable output in a newer epoch retires driving intent.
        // Leave terminal acknowledgements to fail() above. Never resume a held recovery sample.
        val outputReleased = !ack.ready && !ack.armed && !ack.recovering && ack.epoch > view.epoch
        val lostGrant = phase == DrivePhase.ARM_PENDING && ack.command == command.id &&
            ack.epoch == requestedEpoch + 2 // grant and withdrawal in the same control exchange
        // A grant/challenge, controller loss and our own stop can each retire one epoch.
        // Admit only the extra released state. Never confirm a stop before its command ACK.
        if (phase == DrivePhase.STOP_PENDING && outputReleased && releaseEpochLimit == view.epoch + 2 &&
            ack.epoch == releaseEpochLimit + (if (ack.command == command.id) 1 else 0))
            releaseEpochLimit++
        if (outputReleased && (phase == DrivePhase.DRIVING || phase == DrivePhase.RECOVERING || lostGrant)) {
            clearPosture(now, ack.reason)
            pcRecovering = false
            activationAfter = now
            armDenials = 0
            phase = DrivePhase.PAUSED
            confirmed = ack.command == command.id
        } else when(phase) {
            DrivePhase.STOP_PENDING -> if (ack.command == command.id) {
                if (ack.armed || ack.recovering || ack.epoch !in (view.epoch + 1)..releaseEpochLimit) {
                    fail("PC state changed while releasing controls", now)
                    return@synchronized
                }
                if (posture && !ack.postureSuspended) clearPosture(now, "Receiver declined suspension")
                if (posture) pauses.transient("Posture suspension entered", now, "epoch=${ack.epoch}")
                activationAfter = now
                phase = DrivePhase.PAUSED
                confirmed = true
            } else if (ack.epoch > releaseEpochLimit - 1) {
                fail("Unexpected PC state while releasing controls", now)
                return@synchronized
            }
            DrivePhase.ARM_PENDING -> if (ack.command == command.id) {
                when {
                    ack.armed && ack.ready && ack.sync && !ack.recovering && ack.epoch == requestedEpoch + 1 -> {
                        if (posture && command.name == "posture-arm") {
                            pauses.transient("Posture reacquisition authorized and completed", now,
                                "epoch=${ack.epoch} sample-to-grant-us=${now-postureReacquiredAt} angle=${snapshot?.gyroAngle}")
                            posture = false
                            postureProofAt = 0L
                            postureGrant = true
                        }
                        generation++
                        grantedSince = now
                        armDenials = 0
                        phase = DrivePhase.DRIVING
                    }
                    !ack.armed && !ack.recovering && ack.epoch == requestedEpoch && (!ack.ready || ++armDenials < 3) -> {
                        // The PC may lose neutral readiness before the request arrives. Require new proof before retrying.
                        if (posture && !ack.postureSuspended) clearPosture(now, "Receiver withdrew posture authorization")
                        if (posture) {
                            pauses.transient("Posture arm declined; waiting for fresh proof", now)
                            armDenials = 0
                        }
                        activationAfter = now
                        phase = DrivePhase.PAUSED
                        confirmed = true
                    }
                    else -> {
                        fail(ack.reason, now)
                        return@synchronized
                    }
                }
            } else if (ack.epoch != requestedEpoch || ack.armed || ack.recovering) {
                fail("PC state changed while preparing controls", now)
                return@synchronized
            }
            DrivePhase.DRIVING -> when {
                ack.recovering -> {
                    postureGrant = false
                    require(ack.epoch>view.epoch)
                    recoverySince=now;recoveryBaseEpoch=view.epoch;challengeObserved=now;pcRecovering=true
                    pauses.transient("PC: "+ack.reason,now);timing.pause(now,"Temporary neutral: "+ack.reason,view.phase,view.armGeneration,command.id)
                    phase=DrivePhase.RECOVERING
                }
                !ack.armed -> { fail(ack.reason, now); return@synchronized }
                else -> require(ack.epoch==view.epoch || (progressed && ack.epoch>view.epoch))
            }
            DrivePhase.RECOVERING -> {
                if(ack.recovering && ack.epoch>recoveryBaseEpoch) {
                    // The PC can recover and suspend again between two observed ACKs.
                    // Only a completed fresh-source admission is progress.
                    if (progressed) {
                        require(ack.epoch > view.epoch)
                        recoverySince = now
                    }
                    if(!pcRecovering || ack.epoch!=view.epoch) challengeObserved=now
                    pcRecovering=true
                } else if(ack.command>=command.id) {
                    if(ack.armed && pcRecovering && progressed && ack.epoch>recoveryBaseEpoch) {
                        phase=DrivePhase.DRIVING;pcRecovering=false;pauses.recovered(now)
                    } else if(!ack.armed) {
                        fail(ack.reason, now); return@synchronized
                    }
                }
            }
            DrivePhase.PAUSED -> {
                if (posture && !ack.postureSuspended) clearPosture(now, "Receiver withdrew posture authorization")
                if (ack.armed || ack.recovering || ack.epoch != view.epoch) {
                    fail("Unexpected PC control state", now)
                    return@synchronized
                }
                confirmed = ack.command == command.id
            }
        }
        val reason=when(phase) {
            DrivePhase.ARM_PENDING -> "Arming · waiting for PC acknowledgement"
            DrivePhase.STOP_PENDING -> "Releasing controls · waiting for PC acknowledgement"
            DrivePhase.RECOVERING -> "Recovering · output neutral"
            else -> ack.reason
        }
        if (ack.epoch != view.epoch || phase == DrivePhase.RECOVERING) cancelButtons(now)
        else if (!ack.ready || !ack.sync || phase != DrivePhase.DRIVING || generation != view.armGeneration)
            digital?.cancelAll(now)
        val next=LinkView(true,ack.armed,ack.ready,ack.sync,ack.epoch,generation,reason,ack.real,
            if(phase==DrivePhase.DRIVING) LinkStage.DRIVING else if(ack.ready && ack.sync) LinkStage.READY else LinkStage.SYNCHRONIZING,
            phase,confirmed,neutralConfirmed(ack.armed,ack.epoch,now),view.feedbackDelayed,
            movementAuthority = view.movementAuthority)
        lastRecoveries=ack.recoveries
        flight?.add(FlightKind.CONTROL, now, flightSession, ack.epoch, a=ack.command,
            b=phase.ordinal.toLong(), c=generation, d=ack.recoveries,
            flags=(if(ack.armed) 1 else 0) or (if(ack.recovering) 2 else 0) or
                (if(ack.sync) 4 else 0) or (if(ack.ready) 8 else 0) or (if(confirmed) 16 else 0),
            reason=if(progressed) FlightReason.RECOVERED else FlightReason.ACCEPTED)
        publish(next, HudEvent.CONTROL_ACK, now)
        if (!interactive && phase == DrivePhase.DRIVING)
            releaseLocked("Interactive controls suspended", now)

    }
    fun plan(snapshot: PhoneSnapshot, now: Long, feedbackUs: Long): SendPlan? =
        planInto(SendPlan(0, false, false), snapshot, now, feedbackUs)

    internal fun planInto(destination: SendPlan, snapshot: PhoneSnapshot, now: Long, feedbackUs: Long,
                          latestInput: (() -> PhoneSnapshot)? = null): SendPlan? = synchronized(gate) {
        senderFreshness = null
        if(closed || !view.connected) return@synchronized null
        terminalReason?.let { return@synchronized destination.reset(view.epoch, false, false, disconnect = it) }
        if((view.phase==DrivePhase.STOP_PENDING || view.phase==DrivePhase.ARM_PENDING) && now-pendingSince>2_000_000) {
            refreshNeutral(now)
            return@synchronized destination.reset(view.epoch, false, false, fail("PC control acknowledgement timed out", now))
        }
        val delayed=SenderHealth.feedbackDelayed(now,feedbackUs)
        refreshNeutral(now,delayed)
        if (posture && view.phase == DrivePhase.ARM_PENDING && !postureSample(snapshot, now))
            releaseLocked("Fresh gyro posture proof unavailable", now)
        val retired = snapshot.movementAuthority !== view.movementAuthority
        // A delayed sender may have sampled its clock after a new publication.
        // Do not suspend that owner based on a superseded, retired sample.
        if (retired && latestInput != null && latestInput() !== snapshot) return@synchronized null
        if (!retired) activateWhenReady(snapshot, now)
        if (posture && (view.phase == DrivePhase.PAUSED || view.phase == DrivePhase.ARM_PENDING)) {
            val proof = postureSample(snapshot, now)
            return@synchronized destination.reset(view.epoch, false, false, phase = view.phase, withoutInput = !proof).also {
                it.physicalNeutralEligible = false
                it.postureProof = proof
                it.postureBoundary = postureLostAt
            }
        }
        if (view.phase == DrivePhase.ARM_PENDING) {
            // The control tick can outlive the Receiver's existing proof. Keep a genuinely
            // neutral, fresh sample available in the pending epoch while the grant is in flight.
            val neutral = interactive && !disconnecting && snapshot.gyro == command.gyro &&
                snapshot.activationInputBlock(now, requestedEpoch) == ResumeBlock.NONE
            return@synchronized destination.reset(view.epoch, false, false, phase = view.phase, withoutInput = !neutral)
        }
        if (view.phase == DrivePhase.STOP_PENDING ||
            (!interactive && view.phase != DrivePhase.RECOVERING)) {
            // Keep the UDP cadence without presenting a fresh input during a TLS transition.
            return@synchronized destination.reset(view.epoch, false, false,
                phase = view.phase, withoutInput = true)
        }
        if (view.phase == DrivePhase.RECOVERING && (!interactive || snapshot.producedUs <= interactiveSince)) {
            if (now - recoverySince >= RECOVERY_WINDOW_US)
                return@synchronized destination.reset(view.epoch, false, false, fail("Input recovery timed out", now))
            else return@synchronized destination.reset(view.epoch, false, false, suspend = true, phase = view.phase, withoutInput = true)
        }
        // A sender delayed between reading the mailbox and sampling its clock
        // can otherwise suspend the live owner based on its private old read.
        // Only skip when the actual movement mailbox has also advanced.
        if (digital != null && (now - snapshot.producedUs > 50_000 || snapshot.producedUs <= interactiveSince) &&
            view.phase == DrivePhase.DRIVING &&
            digital?.progressedSince(snapshot.producedUs, now) == true) {
            val newer = latestInput?.invoke()
            if (newer != null && newer.producedUs > snapshot.producedUs &&
                newer.movementAuthority === view.movementAuthority && newer.recoveryEpoch == view.epoch &&
                newer.armGeneration == view.armGeneration && newer.enabled &&
                now - newer.producedUs <= 50_000) return@synchronized null
        }
        val health=SenderHealth.interruption(snapshot,now,feedbackUs)
        if(view.phase==DrivePhase.DRIVING || view.phase==DrivePhase.RECOVERING) {
            // Lifecycle disable takes precedence over stale UI/feedback classification.
            // An engine pause published before the grant belongs to the previous generation.
            // Let the existing generation check and bounded recovery handle it.
            val oldEnginePause = snapshot.disabledReason == DisabledReason.ENGINE_PAUSED &&
                snapshot.armGeneration != view.armGeneration
            if(health!=null && !health.recoverable && !oldEnginePause) {
                if (view.phase == DrivePhase.DRIVING && now - grantedSince <= 50_000 &&
                    snapshot.armGeneration != view.armGeneration) return@synchronized null
                return@synchronized destination.reset(view.epoch, false, false, fail(health.message, now))
            }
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
            if(now-recoverySince>=RECOVERY_WINDOW_US)
                return@synchronized destination.reset(view.epoch, false, false, fail("Input recovery timed out", now))
            else {
                // Only the input owner can publish the new epoch. Never relabel a cached snapshot here.
                val fresh=!retired && pcRecovering && health==null && snapshot.armGeneration==view.armGeneration &&
                    snapshot.recoveryEpoch==view.epoch && snapshot.producedUs>challengeObserved
                return@synchronized destination.reset(view.epoch,fresh,false,suspend=!fresh,phase=view.phase).also {
                    it.movementAuthority = snapshot.movementAuthority
                    if (!fresh) it.freshness = freshnessDecision?.takeIf { decision -> decision.command == command.id }
                }
            }
        }
        val active=view.phase==DrivePhase.DRIVING && view.armed
        // Preserve the normal freshness checks above even if the owner freezes
        // between retirement and neutral publication. Never capture digital
        // state for retired movement or allow it to acquire the newer identity.
        if (active && retired) return@synchronized null
        val buttonInteractive = interactive && !disconnecting && (active || view.phase == DrivePhase.PAUSED && view.releaseConfirmed) &&
            snapshot.producedUs > interactiveSince && now - snapshot.producedUs in 0..50_000
        if (!buttonInteractive || !gameButtonEligible()) cancelButtons(now)
        destination.reset(view.epoch,active,false,phase=view.phase,
            buttonInteractive = buttonInteractive, gameTapUs = gameTap.current(now, view.epoch)).also {
            it.movementAuthority = snapshot.movementAuthority
            if (active && buttonInteractive && digital?.capture(it, now, snapshot.producedUs) == false)
                return@synchronized null
            it.physicalNeutralEligible = view.phase == DrivePhase.PAUSED &&
                snapshot.activationInputBlock(now, view.epoch) == ResumeBlock.NONE
        }
    }
    fun close(now: Long = 0)=synchronized(gate) {
        clearPosture(now, "session retired")
        closed=true;sentPlans.clear();pcRecovering=false
        cancelButtons(now)
        publish(view.copy(connected=false,armed=false,phase=DrivePhase.PAUSED,releaseConfirmed=false,neutralConfirmed=false),
            HudEvent.SESSION_CLOSE, now)
    }
    private fun capture(message: String, now: Long, detail: String="") {
        if(pauses.capture(message,now,detail)) timing.pause(now,message,view.phase,view.armGeneration,command.id)
        pauseReason = pauses.reason
    }
}
