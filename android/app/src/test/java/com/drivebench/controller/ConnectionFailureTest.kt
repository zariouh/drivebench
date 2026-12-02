package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.io.IOException
import java.net.SocketException

class ConnectionFailureTest {
    @Test fun bindingFailureKeepsActualStageAndNativeCause() {
        val trace=ConnectionTrace()
        val error=IOException("Could not bind",SocketException("Binding socket: EACCES (Permission denied)"))
        val shown=trace.fail(ConnectionStep.WIFI_BIND,error)
        assertTrue(shown.contains("WIFI_BIND"));assertTrue(shown.contains("SocketException"));assertTrue(shown.contains("EACCES"))
    }
    @Test fun reportNeverIncludesBootstrapOrSessionSecrets() {
        val trace=ConnectionTrace();val token="q".repeat(43);val key="R".repeat(44)
        trace.event("drivebench://pair?v=1&token=$token")
        trace.fail(ConnectionStep.SESSION_SETUP,IOException("credential=$token inputKey=$key"))
        val report=trace.report("0.3.2")
        assertFalse(report.contains(token));assertFalse(report.contains(key));assertFalse(report.contains("drivebench://"))
    }
    @Test fun exceptionAndHistorySizesStayBounded() {
        val trace=ConnectionTrace();repeat(100) { trace.event("event-$it "+"abc ".repeat(100)) }
        val shown=trace.fail(ConnectionStep.TLS_HANDSHAKE,IOException("failure ".repeat(1000)))
        assertTrue(shown.length<=220);assertTrue(trace.report("0.3.2").length<=7000)
        assertFalse(trace.report("0.3.2").contains("event-0 "))
    }
    @Test fun failedAttemptWithoutTrafficIsIncludedByBothProductionZipWriters() {
        val sensitive = "drivebench://pair?v=1&token=privateToken123"
        val cause = IOException(sensitive, SocketException("EHOSTUNREACH at privateAddress"))
        val failure = PairingFailure.capture(750L, ConnectionStep.TCP_CONNECT, PairingOutcome.FAILED, cause)
        val evidence = ConnectionExport(failure, "Wi-Fi lock request state: held=false")
        for (full in listOf(false, true)) {
            val bytes = java.io.ByteArrayOutputStream()
            if (full) FlightArchive(FlightRecorder(), "test", "run", 1, "utc", 35, 1)
                .write(bytes, 1, connection = evidence)
            else writeHudArchive(bytes, "{}", evidence) { zip ->
                zip.putNextEntry(java.util.zip.ZipEntry("hud-transitions.csv"))
                zip.closeEntry()
            }
            java.util.zip.ZipInputStream(bytes.toByteArray().inputStream()).use { zip ->
                var report: String? = null
                while (true) {
                    val entry = zip.nextEntry ?: break
                    if (entry.name == "connection.txt") report = zip.readBytes().decodeToString()
                }
                val saved = requireNotNull(report)
                assertTrue("stage=TCP_CONNECT" in saved && "elapsed_us=750" in saved)
                assertTrue("IOException -> SocketException" in saved && "socket_code=EHOSTUNREACH" in saved)
                assertTrue("held=false" in saved)
                assertFalse("privateToken123" in saved || "privateAddress" in saved || "drivebench://" in saved)
            }
        }
    }

    @Test fun timeoutWithoutAnExceptionDoesNotInventOne() {
        val unavailable = PairingFailure.capture(50, ConnectionStep.WIFI_SELECTION, PairingOutcome.WIFI_UNAVAILABLE)
        assertTrue(unavailable.exceptionTypes.isEmpty())
        assertNull(unavailable.socketCode)
        assertEquals(PairingOutcome.WIFI_UNAVAILABLE, unavailable.outcome)
    }

    @Test fun startingNewAttemptClearsOldFailure() {
        val trace=ConnectionTrace();trace.fail(ConnectionStep.TCP_CONNECT,IOException("old failure"));trace.reset()
        trace.event(ConnectionStep.TLS_CONTEXT.name)
        assertFalse(trace.report("0.3.2").contains("old failure"));assertTrue(trace.report("0.3.2").contains("TLS_CONTEXT"))
    }
}
