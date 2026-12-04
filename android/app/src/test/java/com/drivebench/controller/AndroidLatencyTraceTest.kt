package com.drivebench.controller

import java.io.StringWriter
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class AndroidLatencyTraceTest {
    @Test fun latestTouchSurvivesAReplacedSnapshotAndNeutralPacketsHaveNoTouch() {
        val recorder = AndroidLatencyTrace()
        recorder.start(minimal = false)
        val run = recorder.active!!
        recorder.touch(100)
        recorder.touch(120)
        recorder.publish(run, 150)
        val stamp = recorder.publish(run, 170)
        assertEquals(150L, stamp.touchPublicationUs)
        run.sent(8, 1, stamp, 180, 0, 182, 184, 185, 190, 168, 168, true)
        run.sent(8, 2, stamp, 200, 20, 202, 204, 205, 210, 168, 168, false)
        run.event(AndroidLatencyTrace.Event.feedback, 8, 3, 211, 212, 217, 2, 4)
        run.warning(true, 8, 218)
        run.warning(true, 8, 219)
        run.warning(false, 8, 223)
        val csv = StringWriter()
        recorder.stop()!!.write(csv)
        assertNull(recorder.active)
        assertEquals(listOf(
            "drivebench-latency-v1,android",
            "build,${BuildConfig.VERSION_NAME},${BuildConfig.SOURCE_REVISION}",
            "publication,150,120,2",
            "send,8,1,170,150,180,0,182,184,185,190,168,168,1",
            "send,8,2,170,0,200,20,202,204,205,210,168,168,0",
            "coverage,1,2,0,${AndroidLatencyTrace.CAPACITY}",
            "feedback,8,3,211,212,217,2,4",
            "feedbackWarning,8,0,218,0,0,0,1",
            "feedbackWarning,8,0,223,0,0,0,0",
            "event-coverage,3,0,${AndroidLatencyTrace.EVENT_CAPACITY}"
        ), csv.toString().trimEnd().lines())
    }

    @Test fun captureIsBoundedAndNewRunClearsOldTouchLineage() {
        val recorder = AndroidLatencyTrace()
        recorder.start(minimal = false)
        val first = recorder.active!!
        recorder.touch(100)
        val stamp = recorder.publish(first, 110)
        repeat(AndroidLatencyTrace.CAPACITY + 1) {
            first.sent(8, (it + 1L), stamp, 120, 0, 122, 124, 125, 130, 110, 100, true)
        }
        assertEquals(false, first.hasRoom)
        val csv = StringWriter()
        recorder.stop()!!.write(csv)
        assertEquals("coverage,1,${AndroidLatencyTrace.CAPACITY + 1},0,${AndroidLatencyTrace.CAPACITY}",
            csv.toString().lineSequence().first { it.startsWith("coverage,") })
        recorder.start(minimal = false)
        assertEquals(0L, recorder.publish(recorder.active!!, 200).touchPublicationUs)
    }
}
