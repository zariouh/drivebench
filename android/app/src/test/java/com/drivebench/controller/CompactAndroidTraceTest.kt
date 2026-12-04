package com.drivebench.controller

import java.io.StringWriter
import org.junit.Assert.*
import org.junit.Test

class CompactAndroidTraceTest {
    @Test fun stoppedRunExportsSummariesAndKeepsOnlyTheRecentTail() {
        val trace = AndroidLatencyTrace()
        trace.start("USB scoped link", minimal = true)
        val run = checkNotNull(trace.active)
        val compact = checkNotNull(run.compact)
        assertThrows(IllegalStateException::class.java) { run.write(StringWriter()) }
        for (sequence in 1L..200L) {
            compact.sent(1, sequence, 50_000 * sequence, 10_000, 80, true)
        }
        compact.failed(1, 201, 10_000_010)
        run.event(AndroidLatencyTrace.Event.feedback, 1, 10, 200_000, 200_035, 200_100, 15)
        run.event(AndroidLatencyTrace.Event.feedback, 1, 12, 310_000, 310_050, 310_150, 21)
        run.connectionWarning(HudState.FEEDBACK_DELAY, 1, 315_000)
        run.connectionWarning(HudState.FEEDBACK_DELAY, 1, 316_000)
        run.connectionWarning(null, 1, 320_000)
        assertSame(run, trace.stop())
        assertNull(trace.active)
        compact.sent(1, 201, 10_050_000, 10, 20, true)
        val output = StringWriter().also(run::write).toString().lineSequence().toList()
        assertEquals("drivebench-latency-minimal-v1,android", output.first())
        assertTrue(output.contains("transport,USB scoped link"))
        assertTrue(output.contains("coverage,sender,200,200,1,201,73,1,1,200,50000,10000000"))
        assertEquals(128, output.count { it.startsWith("outlier,sender,") })
        assertTrue(output.contains("outlier,sender,2,1,201,10000010,0,0,0,0"))
        assertTrue(output.any { it.startsWith("metric,sender-armed-gap,50000,") })
        assertTrue(output.any { it.startsWith("metric,feedback-gap,110000,") })
        assertTrue(output.contains("outlier,feedback,1,1,12,310000,110000,150,21,0"))
        assertEquals(2, output.count { it.startsWith("outlier,warning,") })
        assertFalse(output.any { it.startsWith("publication,") || it.startsWith("send,") })
    }

    @Test fun armedSubmissionSpacingRestartsAfterReleaseOrSessionChange() {
        val trace = AndroidLatencyTrace()
        trace.start(minimal = true)
        val compact = checkNotNull(trace.active?.compact)
        compact.sent(4, 1, 10, -1, 5, true)
        compact.sent(4, 2, 20, 0, 5, false)
        compact.sent(4, 3, 550_000, 0, 5, true)
        compact.sent(4, 4, 567_000, 0, 5, true)
        compact.sent(5, 1, 700_000, 0, 5, true)
        val output = StringWriter().also(checkNotNull(trace.stop())::write).toString()
        assertTrue("metric,sender-armed-gap,17000," in output)
        assertFalse("outlier,sender," in output)
    }
}
