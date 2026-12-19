package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.util.PriorityQueue

class ControlCenterPresentationTest {
    private class Frames {
        val pending = linkedSetOf<Runnable>()
        fun post(frame: Runnable) { assertTrue(pending.add(frame)) }
        fun cancel(frame: Runnable) { pending.remove(frame) }
        fun next() {
            val callbacks = pending.toList()
            pending.clear()
            callbacks.forEach { it.run() }
        }
        fun drain() { repeat(20) { if (pending.isNotEmpty()) next() }; assertTrue(pending.isEmpty()) }
    }

    @Test fun usesRailOnlyWhenLabelsAndSettingsCanFit() {
        assertEquals(ControlCenterLayout(560, 172), ControlCenterLayout.fit(560, 1.3f))
        assertNull(ControlCenterLayout.fit(559, 1f).railDp)
        assertNull(ControlCenterLayout.fit(600, 1.31f).railDp)
        assertEquals(ControlCenterLayout(600, 172), ControlCenterLayout.fit(832, 1f))
        assertEquals(ControlCenterLayout(600, 172), ControlCenterLayout.fit(640, 1f))
        assertEquals(ControlCenterLayout(480, null), ControlCenterLayout.fit(480, 1f))
        assertEquals(ControlCenterLayout(600, null), ControlCenterLayout.fit(640, 2f))
        assertEquals(ControlCenterLayout(600, null), ControlCenterLayout.fit(880, 2f))
        assertEquals(ControlCenterLayout(360, null), ControlCenterLayout.fit(360, 2.5f))
    }

    @Test fun pairingActionsOnlyShareARowWhenBothLabelsAndGapFit() {
        // Widths represent measured buttons, including horizontal padding and minimum touch width.
        assertTrue(ControlCenterLayout.actionsFit(380, 188, 154, 8))
        assertFalse(ControlCenterLayout.actionsFit(349, 188, 154, 8))
        assertTrue(ControlCenterLayout.actionsFit(350, 188, 154, 8))
        assertFalse(ControlCenterLayout.actionsFit(456, 270, 221, 8))
    }

    @Test fun slidersAndPairedContentStackWhenSpaceOrFontScaleRequiresIt() {
        val target = ControlCenterLayout.fit(832, 1f)
        assertTrue(ControlCenterLayout.inlineRows(target.panelDp - target.railDp!! - 28, 1f))
        assertTrue(ControlCenterLayout.inlineRows(360, 1.2f))
        assertFalse(ControlCenterLayout.inlineRows(359, 1f))
        assertFalse(ControlCenterLayout.inlineRows(612, 1.5f))
        assertFalse(ControlCenterLayout.inlineRows(332, 2f))
        assertEquals(48, CONTROL_CENTER_TARGET_DP)
    }

    @Test fun firstAccessBuildsOneGroupAndRevisitsReuseAllFourPages() {
        val frames = Frames()
        val opened = mutableListOf<Int>()
        val groups = IntArray(4)
        val pages = ControlCenterPageWork(4, { index ->
            opened.add(index)
            sequence<Unit> {
                repeat(4) {
                    groups[index]++
                    yield(Unit)
                }
            }.iterator()
        }, frames::post, frames::cancel)

        for (index in 0..3) {
            pages.select(index)
            assertEquals(index + 1, opened.size)
            assertEquals(1, groups[index])
            frames.next()
            assertEquals(2, groups[index])
            frames.drain()
            assertEquals(4, groups[index])
        }
        for (index in 3 downTo 0) pages.select(index)
        assertEquals(listOf(0, 1, 2, 3), opened)
        assertTrue(frames.pending.isEmpty())
    }

    @Test fun rapidSwitchAndCloseCancelPendingWorkAndResumePartialPage() {
        val frames = Frames()
        val visits = mutableListOf<Pair<Int, Int>>()
        val build = { index: Int ->
            sequence<Unit> {
                repeat(5) { group -> visits.add(index to group); yield(Unit) }
            }.iterator()
        }
        val pages = ControlCenterPageWork(4, build, frames::post, frames::cancel)
        pages.select(0)
        pages.select(1)
        pages.select(3)
        frames.next()
        assertEquals(listOf(0 to 0, 1 to 0, 3 to 0, 3 to 1), visits)
        pages.pause()
        frames.drain()
        assertEquals(4, visits.size)
        pages.select(1)
        frames.next()
        assertEquals(1 to 1, visits.last())
        pages.pause()
        // A new settings session owns fresh pages and no callbacks from the closed one.
        ControlCenterPageWork(4, build, frames::post, frames::cancel).select(0)
        frames.drain()
        assertEquals((0..4).map { 0 to it }, visits.takeLast(5))
    }

    @Test fun splitsSimulatedConstructionWithoutDeferringAMonolithicBlock() {
        val baseline = replay(staged = false)
        val candidate = replay(staged = true)
        assertEquals(66, baseline.longestConstructionMs)
        assertEquals(12, candidate.longestConstructionMs)
        assertTrue(baseline.worstObservedAgeMs > 50)
        assertTrue(candidate.worstObservedAgeMs <= 28)
        assertEquals(baseline.workMs, candidate.workMs)
        println("Synthetic construction max ${baseline.longestConstructionMs} -> ${candidate.longestConstructionMs} ms, " +
            "observed snapshot-age max ${baseline.worstObservedAgeMs} -> ${candidate.worstObservedAgeMs} ms")
    }

    private data class Timing(val longestConstructionMs: Int, val worstObservedAgeMs: Int, val workMs: Int)

    /** A deterministic looper with 16-ms input fallback and 60-Hz sender observations. */
    private fun replay(staged: Boolean): Timing {
        data class Event(val at: Int, val id: Int, val action: Runnable)
        val queue = PriorityQueue(compareBy(Event::at, Event::id))
        val publications = mutableListOf(0)
        val work = intArrayOf(10, 10, 12, 12, 11, 11)
        var now = 0
        var id = 0
        var total = 0
        var longest = 0
        fun schedule(at: Int, runnable: Runnable) { queue.add(Event(at, id++, runnable)) }
        fun construct(ms: Int) { now += ms; total += ms; longest = maxOf(longest, ms) }
        for (target in 16..192 step 16) schedule(target, Runnable { publications.add(now) })
        schedule(0, Runnable {
            if (staged) {
                ControlCenterPageWork(4, {
                    sequence<Unit> { for (ms in work) { construct(ms); yield(Unit) } }.iterator()
                }, { schedule((now / 16 + 1) * 16, it) }, { frame -> queue.removeAll { it.action == frame } })
                    .select(1)
            } else {
                construct(work.sum())
            }
        })
        while (queue.isNotEmpty()) {
            val event = queue.remove()
            now = maxOf(now, event.at)
            event.action.run()
        }

        // Observe just before the next publication if the sender and looper share a timestamp.
        val worst = (1..11).maxOf { packet ->
            val at = (packet * (1000.0 / 60)).toInt()
            at - publications.last { it < at }
        }
        return Timing(longest, worst, total)
    }
}
