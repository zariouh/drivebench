package com.drivebench.controller

import java.io.Writer
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReferenceArray

internal enum class HudEvent { RENDER, PUBLICATION, FEEDBACK, CONTROL_ACK, STOP, RESUME, SESSION_OPEN, SESSION_CLOSE,
    FOREGROUND, BACKGROUND, UI_CONTENT_CHANGED, RESUME_SESSION_CHANGED, FLICKER_TRIGGER }

internal class HudTransitionRecorder(private val onTrigger: (Long) -> Unit = {}) {
    internal data class Row(
        val order: Long, val event: HudEvent, val status: CockpitConnection,
        val block: ResumeBlock, val from: HudState?, val to: HudState?, val action: CockpitAction?,
        val foreground: Boolean, val visible: Boolean, val changed: Boolean, val textChanged: Boolean
    )

    private val position = AtomicLong()
    private val recent = AtomicReferenceArray<Row>(512)
    @Volatile private var preserved = emptyList<Pair<Long, List<Row>>>()

    // Only the Android main thread observes the rendered HUD and detects alternations.
    private var last: Row? = null
    private var readyAt = 0L
    private var waiting = false
    private var lastTrigger = 0L
    private var triggers = 0L

    private fun record(event: HudEvent, status: CockpitConnection, block: ResumeBlock = status.resumeBlock(),
        from: HudState? = null, to: HudState? = null, action: CockpitAction? = null,
        foreground: Boolean = false, visible: Boolean = false, changed: Boolean = false, textChanged: Boolean = false): Row {
        // Never retain the display string, PC-supplied reason, or settings from a live snapshot.
        val clean = status.copy(view = status.view.copy(reason = ""), pauseReason = null)
        val row = Row(position.incrementAndGet(), event, clean, block, from, to, action, foreground, visible, changed, textChanged)
        val index = row.order.toInt() and (recent.length() - 1)
        val prior = recent.get(index)
        if (prior == null || prior.order < row.order) recent.compareAndSet(index, prior, row)
        return row
    }

    fun publication(event: HudEvent, status: CockpitConnection, block: ResumeBlock = status.resumeBlock()) {
        record(event, status, block)
    }

    fun lifecycle(event: HudEvent, status: CockpitConnection) {
        readyAt = 0
        waiting = false
        record(event, status)
    }

    fun rendered(status: CockpitConnection, state: HudState, action: CockpitAction, gyroReady: Boolean,
        foreground: Boolean, visible: Boolean, changed: Boolean, textChanged: Boolean = false) {
        val before = last
        val safety = status.resumeBlock()
        val block = if (!gyroReady && safety == ResumeBlock.NONE) ResumeBlock.GYRO_NOT_READY else safety
        val sameContext = before != null && before.status.session == status.session &&
            before.status.view.epoch == status.view.epoch && before.status.view.phase == status.view.phase &&
            before.status.evidence.command == status.evidence.command && before.foreground == foreground && before.visible == visible
        val sameRender = sameContext && before?.to == state && before.action == action && before.block == block &&
            before.status.view.neutralConfirmed == status.view.neutralConfirmed && before.status.feedbackFresh == status.feedbackFresh
        if (sameRender && !changed) return
        val row = record(if (sameRender) HudEvent.UI_CONTENT_CHANGED else HudEvent.RENDER,
            status, block, before?.to, state, action, foreground, visible, changed, textChanged)
        last = row
        if (!sameContext || !foreground || !visible || status.session == 0L ||
            status.view.phase != DrivePhase.PAUSED) {
            readyAt = 0
            waiting = false
        }
        if (!foreground || !visible || status.session == 0L || status.view.phase != DrivePhase.PAUSED) return
        val now = status.sampledAtUs
        when (state) {
            HudState.TAP_RESUME -> if (action == CockpitAction.RESUME) {
                if (waiting && readyAt > 0 && now - readyAt in 1..750_000 && (triggers == 0L || now - lastTrigger >= 2_000_000)) {
                    triggers++
                    lastTrigger = now
                    record(HudEvent.FLICKER_TRIGGER, status, block, before?.to, state, action, foreground, visible, changed, textChanged)
                    onTrigger(row.order)
                }
                if (waiting || readyAt == 0L) readyAt = now
                waiting = false
            }
            HudState.WAITING_NEUTRAL, HudState.WAITING_PC -> {
                if (before?.to == HudState.TAP_RESUME && sameContext) readyAt = before.status.sampledAtUs
                // A ready HUD can be steady for minutes before a short wait. Anchor at the first wait.
                if (!waiting && readyAt > 0) readyAt = now
                waiting = readyAt > 0
            }
            else -> { readyAt = 0; waiting = false }
        }
    }

    private fun rows(first: Long, end: Long): List<Row> = (first.coerceAtLeast(1)..end).mapNotNull { order ->
        recent.get(order.toInt() and (recent.length() - 1))?.takeIf { it.order == order }
    }

    /** Called on the existing diagnostics worker after one second of post-trigger context. */
    fun preserve(order: Long) {
        val end = minOf(position.get(), order + 128)
        preserved = (preserved + (order to rows(order - 128, end))).takeLast(4)
    }

    internal fun snapshot(): List<Row> {
        val end = position.get()
        return rows(end - recent.length() + 1, end)
    }

    fun write(out: Writer) {
        out.appendLine("trigger_order,order,event,at_us,session,epoch,publication,phase,previous_hud,new_hud,action,resume_enabled,rejection,neutral_eligible,proof_age_us,proof_epoch,proof_input_seq,feedback_fresh,feedback_age_us,feedback_seq,echoed_input_seq,echo_age_us,echo_epoch,feedback_flags,echo_result,socket_receipt_us,pc_generated_us,pc_signed_us,armed,host_ready,clock_synced,release_confirmed,connected,disconnecting,command,command_id,ack_id,foreground,cockpit_visible,visual_changed,hud_text_changed")
        fun emit(trigger: Long, row: Row) {
            val s = row.status
            val v = s.view
            val e = s.evidence
            out.appendLine("$trigger,${row.order},${row.event},${s.sampledAtUs},${s.session},${v.epoch},${e.revision},${v.phase}," +
                "${row.from ?: ""},${row.to ?: ""},${row.action ?: ""},${row.action == CockpitAction.RESUME || row.action == null && !s.disconnecting && ConnectionPolicy.canArm(v, s.feedbackFresh)},${row.block}," +
                "${v.neutralConfirmed},${e.proofAge(s.sampledAtUs)},${e.proofEpoch},${e.proofSequence},${s.feedbackFresh},${e.feedbackAge(s.sampledAtUs)}," +
                "${e.feedbackSequence},${e.echo},${if (e.echoSentUs > 0) s.sampledAtUs - e.echoSentUs else -1},${e.echoEpoch},${e.flags},${e.echoResult}," +
                "${e.socketReceiptUs},${e.pcGeneratedUs},${e.pcSentUs},${v.armed},${v.ready},${v.sync},${v.releaseConfirmed},${v.connected},${s.disconnecting},${e.command.name},${e.command.id},${e.ack}," +
                "${row.foreground},${row.visible},${row.changed},${row.textChanged}")
        }
        for ((trigger, records) in preserved) records.forEach { emit(trigger, it) }
        snapshot().forEach { emit(0, it) }
    }
}
