package com.drivebench.controller

/** Wire order follows XInput bits 0..9,12..15. Menu retains its dedicated header and idle gate. */
internal enum class XboxKey(val bit: Int) {
    UP(1), DOWN(2), LEFT(4), RIGHT(8), MENU(16), VIEW(32), L3(64), R3(128),
    LB(256), RB(512), A(4096), B(8192), X(16384), Y(32768)
}

internal enum class DigitalGesture { TAP, HOLD }

/** One authenticated session, serialized by SessionCoordinator.gate. No View or MotionEvent references. */
internal class DigitalInput(private val wake: ChangeWake? = null) {
    private val fields = LanWire.DigitalFields()
    private val tickets = LongArray(14)
    private val pressedAt = LongArray(14)
    private val lastTap = LongArray(14)
    private var committed = 0
    private var nextTicket = 0L
    private var active = false
    private var boundaryUs = 0L
    private var revision = 0L
    var enabled = false
        private set

    fun enable(value: Boolean, now: Long) {
        if (enabled == value) return
        cancelAll(now)
        enabled = value
    }

    fun cancelAll(now: Long) {
        boundaryUs = maxOf(boundaryUs, now)
        if (!active) return
        active = false
        fields.publishedUs = 0
        retireContacts()
    }

    // A page is a new contact generation within the same input-owner lifetime.
    // Never renew the publication or reopen a suspended/expired owner.
    fun changePage(now: Long) {
        if (fresh(now)) retireContacts()
    }

    private fun retireContacts() {
        revision++
        fields.generation++
        fields.held = 0
        committed = 0
        tickets.fill(0)
        fields.tapsUs.fill(0)
        for (i in fields.contacts.indices) fields.contacts[i] += fields.contacts[i] and 1
        wake?.signal()
    }

    // Only called by the main input owner. Check for a gap BEFORE accepting its next heartbeat.
    fun publish(at: Long) {
        if (!enabled || at <= boundaryUs || at < fields.publishedUs) return
        if (active && at - fields.publishedUs >= 50_000) cancelAll(at)
        fields.publishedUs = at
        active = true
    }

    private fun fresh(now: Long): Boolean {
        if (!enabled || !active) return false
        if (now - fields.publishedUs >= 50_000) cancelAll(now)
        return active
    }

    fun owns(key: XboxKey, ticket: Long) = active && ticket != 0L && tickets[key.ordinal] == ticket

    // A fresh slide cannot borrow a steering contact from a retired owner lifetime.
    fun down(key: XboxKey, gesture: DigitalGesture, eventUs: Long, now: Long, originUs: Long = eventUs): Long {
        val i = key.ordinal
        if (key == XboxKey.MENU || !fresh(now) || tickets[i] != 0L ||
            originUs <= boundaryUs || eventUs <= boundaryUs || now - eventUs !in 0L until 40_000L) return 0
        // First contact wins. Keep the opposing direction out through the pulse/retry window.
        if (i < 4) {
            val other = i xor 1
            if (tickets[other] != 0L || recent(other, eventUs)) return 0
        }
        if (recent(i, eventUs)) return 0
        pressedAt[i] = eventUs
        tickets[i] = ++nextTicket
        if (gesture == DigitalGesture.HOLD) {
            fields.contacts[i]++ // Even (released) to odd (new deliberate press).
            fields.held = fields.held or key.bit
            fields.tapsUs[i] = 0
            revision++
            wake?.signal()
        }
        return tickets[i]
    }

    private fun recent(i: Int, at: Long) = lastTap[i] != 0L && at - lastTap[i] < 120_000

    fun finish(key: XboxKey, ticket: Long, eventUs: Long, now: Long, completed: Boolean) {
        val i = key.ordinal
        if (ticket == 0L || ticket != tickets[i] || !fresh(now)) return
        tickets[i] = 0
        val hold = fields.held and key.bit != 0
        val sent = committed and key.bit != 0
        if (hold) {
            fields.held = fields.held and key.bit.inv()
            committed = committed and key.bit.inv()
            fields.contacts[i]++
        }
        // A short hold entirely between transmissions gets one bounded pulse. Never pulse a
        // cancellation, a stale release, or a hold already committed to the socket path.
        val stamp = if (hold) pressedAt[i] else eventUs
        if (completed && eventUs >= pressedAt[i] && eventUs <= now && !sent &&
            now - stamp in 0L until 40_000L && !recent(i, stamp)) {
            fields.tapsUs[i] = stamp
            lastTap[i] = stamp
        } else if (!completed && !hold) {
            fields.contacts[i] += 2
            fields.tapsUs[i] = 0
        }
        revision++
        wake?.signal()
    }

    // Explicit withdrawal can also retire a completed tap during its retry window.
    // A pointer's own CANCEL uses finish(ticket) so it cannot retire a replacement.
    fun withdraw(key: XboxKey) {
        val i = key.ordinal
        if (!active || key == XboxKey.MENU || tickets[i] == 0L && fields.tapsUs[i] == 0L) return
        tickets[i] = 0
        fields.tapsUs[i] = 0
        fields.held = fields.held and key.bit.inv()
        committed = committed and key.bit.inv()
        fields.contacts[i] = (fields.contacts[i] and -2) + 2
        revision++
        wake?.signal()
    }

    // A stale movement read must not suspend a newer publication. The caller
    // also verifies the replacement movement snapshot before skipping the slot.
    fun progressedSince(snapshotUs: Long, now: Long) =
        active && fields.publishedUs > snapshotUs && now - fields.publishedUs < 50_000

    // False drops only this sender slot. An inactive owner permits normal V4.
    fun capture(plan: SendPlan, now: Long, snapshotUs: Long): Boolean {
        if (!fresh(now)) return true
        // The main looper may have published again after the sender sampled its clock.
        // Use only genuine input-owner timestamps and never pre-announce a future edge.
        val stamp = if (fields.publishedUs <= now) fields.publishedUs else {
            if (snapshotUs <= boundaryUs || now - snapshotUs !in 0L until 50_000L) return false
            snapshotUs
        }
        val out = plan.digitalStorage
        out.generation = fields.generation
        out.publishedUs = stamp
        out.held = fields.held
        fields.contacts.copyInto(out.contacts)
        fields.tapsUs.copyInto(out.tapsUs)
        for (i in pressedAt.indices) {
            if (pressedAt[i] > now && out.contacts[i] and 1 != 0) {
                out.contacts[i]--
                out.held = out.held and XboxKey.entries[i].bit.inv()
            }
        }
        out.tapsUs[XboxKey.MENU.ordinal] = plan.gameTapUs
        plan.digitalRevision = revision
        plan.extended = true
        return true
    }

    enum class Decision { COMMIT, REENCODE, DISCARD }

    // Only remove invalidated actions. Never import a newer gesture into an older movement sample.
    fun validate(plan: SendPlan, now: Long): Decision {
        val out = plan.digitalStorage
        if (!fresh(now)) {
            // Actual owner lapse or explicit withdrawal. Retire V5 at the peer.
            plan.extended = false
            return Decision.REENCODE
        }
        // A new lifetime or a private deadline is not evidence of owner loss.
        // A plain V4 here would also revoke valid extended state at the Receiver.
        if (out.generation != fields.generation || now - out.publishedUs !in 0L until 50_000L)
            return Decision.DISCARD
        if (plan.digitalRevision == revision) return Decision.COMMIT
        plan.digitalRevision = revision
        var changed = false
        for (i in fields.contacts.indices) {
            if (out.contacts[i] == fields.contacts[i]) continue
            if (out.held and XboxKey.entries[i].bit == 0 && out.tapsUs[i] == 0L) continue
            // Never consume a replacement press's odd serial in a packet lacking its level.
            out.contacts[i] = fields.contacts[i] and -2
            out.held = out.held and XboxKey.entries[i].bit.inv()
            out.tapsUs[i] = 0
            changed = true
        }
        return if (changed) Decision.REENCODE else Decision.COMMIT
    }

    fun committed(plan: SendPlan) {
        committed = committed or plan.digitalStorage.held
    }
}
