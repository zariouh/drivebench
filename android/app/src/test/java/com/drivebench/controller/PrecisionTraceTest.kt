package com.drivebench.controller

import java.io.StringWriter
import org.junit.Assert.assertTrue
import org.junit.Test

class PrecisionTraceTest {
    @Test fun publicationScopeAndTruncation() {
        val trace = PrecisionTrace(2)
        val p = PhoneSnapshot(publicationId = 7, producedUs = 40)
        trace.begin(31000, 20005, 10, 12, 1, 2)
        trace.publication(p, 41, 42)
        trace.end()
        repeat(2) { trace.publication(p, 43, 44) }
        trace.send(1, 3, p, 45, 46, 47, 48, 49, 44)
        trace.pace(1, 3, 41000, 42000, 43, 49, 50)
        val out = StringWriter().also(trace::write).toString()
        assertTrue(out.contains("db11-pub,7,40,41,42,0,0,0,31000,20005,10,12,1,2"))
        assertTrue(out.contains("db11-pub,7,40,43,44,0,0,0,0,0,0,0,0,0"))
        assertTrue(out.contains("db11-coverage,db11-pub,3,2"))
        assertTrue(out.contains("db11-pace,1,3,41000,42000,43,49,50"))
        assertTrue(out.contains("db11-send,1,3,7,40,45,46,47,48,49,44"))
    }

    @Test fun sparseEventsKeepOriginalIdentityAndDoNotPollutePrefix() {
        val trace = PrecisionTrace(1)
        val p = PhoneSnapshot(publicationId = 7, producedUs = 40)
        trace.publication(p, 42, 43)
        trace.begin(9_000_000, 1_000_000, 0, 1, 1, 0)
        trace.publication(p.copy(publicationId = 8), 9000, 9001)
        trace.end()
        for ((i, t) in listOf(100L, 2100L, 9100L).withIndex()) {
            trace.send(1, i.toLong(), p, t, t, t, t, t+1, t)
            trace.pace(1, i.toLong(), 1, 1, t, t+1, t+2)
        }
        val out = StringWriter().also(trace::write).toString()
        assertTrue(out.contains("db11-tail-pub,8,40,9000,9001"))
        assertTrue(out.contains("db11-coverage,db11-send,3,1"))
        assertTrue(out.contains("db11-tail-send,1,2,7,40,9100,9100,9100,9100,9101,9100,2100,0"))
        assertTrue(out.contains("db11-tail-pace,1,2,"))
        assertTrue(out.contains("db11-coverage,db11-tail-send,1,1"))
    }
}
