package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.zip.ZipInputStream

class FlightRecorderTest {
    @Test fun boundedConcurrentSnapshotsDoNotTear() {
        val ring = FlightRing(64)
        val executor = Executors.newFixedThreadPool(4)
        val start = CountDownLatch(1)
        try {
            val writers = (1L..4L).map { producer ->
                executor.submit {
                    start.await()
                    repeat(60_000) {
                        val value = it.toLong() + 1
                        ring.add(value, FlightKind.INPUT_PLAN, FlightReason.NONE, producer, 1, value, 0,
                            value, value * 3, producer, 0, 0)
                    }
                }
            }
            start.countDown()
            repeat(500) { validate(ring.snapshot(64)) }
            writers.forEach { it.get(10, TimeUnit.SECONDS) }
            val snapshot = ring.snapshot(64)
            validate(snapshot)
            val live = ring.attempts.get() - ring.overwritten.get() - ring.contended.get()
            assertEquals(240_000L, ring.attempts.get())
            assertTrue(live in snapshot.rows.toLong()..64L)
            assertTrue(snapshot.rows + snapshot.unavailable <= 64)
        } finally { executor.shutdownNow() }
    }
    private fun validate(snapshot: FlightRing.Snapshot) {
        var order = 0L
        repeat(snapshot.rows) { index ->
            val offset = index * FlightRing.WIDTH
            val f = snapshot.fields
            assertTrue(f[offset] > order)
            order = f[offset]
            assertEquals(f[offset + 1], f[offset + 8])
            assertEquals(f[offset + 8] * 3, f[offset + 9])
            assertEquals(f[offset + 4], f[offset + 10])
        }
    }

    @Test fun recurringGapsAreCountedAndIncidentArchiveIsBounded() {
        val recorder = FlightRecorder(64)
        repeat(2000) { i ->
            recorder.add(FlightKind.FEEDBACK_VALIDATED, 1_000_000L + i * 1000L, 92L,
                feedback=i+1L, a=150_000, reason=FlightReason.FEEDBACK_GAP, incident=true)
        }
        assertEquals(2000L, recorder.incidentCount.get())
        assertEquals(1L, recorder.incidents.attempts.get())
        assertEquals(2000L, recorder.counts().single().count)
        assertEquals(1_000_000L, recorder.counts().single().firstUs)
        assertEquals(2_999_000L, recorder.counts().single().lastUs)
        val zip = archive(recorder)
        assertEquals(64, zip.getValue("events.jsonl").lineSequence().count { it.isNotEmpty() })
        assertTrue(zip.getValue("manifest.json").contains("\"schema\":1"))
        assertTrue(zip.getValue("timing-summary.json").contains("\"overwritten\":1936"))
    }

    @Test fun proofEventsExplainExpiryAndStaleEchoBeforeEligibilityRecovers() {
        val flight = FlightRecorder(256)
        val state = SessionCoordinator(PauseHistory()).apply {
            this.flight = flight
            flightSession = 76
            connected()
            ack(ControlAck(false,true,true,1,0,"private-sentinel-token",true),1_000_000)
        }
        assertTrue(state.sending(1,SendPlan(1,false,false),1_001_000))
        state.feedback(1,0,1_012_000,12)
        assertTrue(state.cockpitConnection(1_050_000).view.neutralConfirmed)
        state.plan(PhoneSnapshot(),1_151_001,1_012_000)
        assertFalse(state.cockpitConnection(1_151_001).view.neutralConfirmed)
        state.feedback(1,0,1_210_000,15)
        assertFalse(state.activateAt(1_211_000))
        assertTrue(state.sending(2,SendPlan(1,false,false),1_215_000))
        state.feedback(2,0,1_217_000,16)
        assertTrue(state.activateAt(1_218_000))
        state.ack(ControlAck(true,true,true,2,1,"Driving",true),1_219_000)
        assertTrue(state.sending(3,SendPlan(2,false,false),1_220_000))
        state.release(PauseCause.MODE_CHANGED,1_221_000)
        state.ack(ControlAck(false,true,true,3,2,"Preparing",true),1_222_000)
        state.feedback(3,0,1_223_000,17)
        assertFalse(state.activateAt(1_224_000))
        assertTrue(state.sending(4,SendPlan(3,false,false),1_225_000))
        state.feedback(4,0,1_226_000,18)
        assertTrue(state.activateAt(1_227_000))
        val zip = archive(flight)
        val events = zip.getValue("events.jsonl")
        assertTrue(events.contains("\"kind\":\"PROOF\",\"reason\":\"EXPIRED\""))
        assertTrue(events.contains("\"kind\":\"PROOF\",\"reason\":\"DUPLICATE\""))
        assertTrue(events.contains("\"kind\":\"PROOF\",\"reason\":\"WRONG_EPOCH\""))
        assertTrue(events.contains("\"input_seq\":\"3\",\"feedback_seq\":\"17\""))
        assertTrue(events.contains("\"kind\":\"RESUME_ELIGIBILITY\",\"reason\":\"ACCEPTED\""))
        assertTrue(events.contains("\"kind\":\"RESUME_REQUEST\",\"reason\":\"ACCEPTED\""))
        assertFalse(zip.values.any { it.contains("private-sentinel-token") })
    }

    @Test fun archiveIncludesSourceRevisionOnlyWhenAvailable() {
        val flight = FlightRecorder()
        val revision = "0123456789abcdef0123456789abcdef01234567"
        assertTrue(archive(flight, revision).getValue("manifest.json").contains("\"source_revision\":\"$revision\""))
        assertFalse(archive(flight).getValue("manifest.json").contains("source_revision"))
    }

    private fun archive(flight: FlightRecorder, revision: String = ""): Map<String,String> {
        val bytes = ByteArrayOutputStream()
        FlightArchive(flight,"test","test",1,"2026-11-11T00:00:00Z",35,1,revision).write(bytes,flight.events.capacity)
        val entries = mutableMapOf<String,String>()
        ZipInputStream(ByteArrayInputStream(bytes.toByteArray())).use { zip ->
            while (true) {
                val entry = zip.nextEntry ?: break
                entries[entry.name] = zip.readBytes().decodeToString()
            }
        }
        assertEquals(setOf("manifest.json","summary.txt","timing-summary.json","events.jsonl","incidents.jsonl"), entries.keys)
        return entries
    }
}
