package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class AdaptivePedalMapperTest {
    @Test fun matchesIndependentLabBReferenceWithSeparatedNeutralEdges() {
        val resource=javaClass.getResourceAsStream("/adaptive2d-reference.tsv") ?: error("Missing Lab reference vectors")
        val lines=resource.bufferedReader().use { it.readLines().drop(1).filter(String::isNotBlank) }
        assertEquals(756,lines.size)
        for(line in lines) {
            val v=line.split('\t').map(String::toFloat)
            val result=AdaptivePedalMapper.map(v[3],v[4],AdaptivePedalSettings(v[0],v[1],v[2]))
            assertEquals(line,v[5],result.throttle,.00003f)
            assertEquals(line,v[6],result.brake,.00003f)
        }
    }
    @Test fun zeroBoundaryIsReversibleAndHasNoTimedPause() {
        val s=AdaptivePedalSettings()
        val before=AdaptivePedalMapper.map(s.crossoverDp-.001f,120f,s)
        val at=AdaptivePedalMapper.map(s.crossoverDp,120f,s)
        val after=AdaptivePedalMapper.map(s.crossoverDp+.001f,120f,s)
        assertEquals(PedalValues(),at);assertEquals(0f,before.brake,0f);assertEquals(0f,after.throttle,0f)
        assertTrue(before.throttle<.001f && after.brake<.001f)
        assertEquals(PedalValues(1f,0f),AdaptivePedalMapper.map(0f,120f,s))
    }
    @Test fun everyFinitePositionProducesBoundedExclusivePedals() {
        for(s in listOf(AdaptivePedalSettings(),AdaptivePedalSettings(70f,65f,2f),AdaptivePedalSettings(170f,15f,1.5f)))
            for(x in -20..200) for(y in -20..200) {
                val p=AdaptivePedalMapper.map(x.toFloat(),y.toFloat(),s)
                assertTrue(p.throttle.isFinite() && p.brake.isFinite())
                assertTrue(p.throttle in 0f..1f && p.brake in 0f..1f)
                assertFalse(p.throttle>0f && p.brake>0f)
            }
    }
    @Test fun invalidPositionCannotGeneratePositiveInput() {
        val s=AdaptivePedalSettings()
        for(v in listOf(Float.NaN,Float.POSITIVE_INFINITY,Float.NEGATIVE_INFINITY)) {
            assertEquals(PedalValues(),AdaptivePedalMapper.map(v,100f,s))
            assertEquals(PedalValues(),AdaptivePedalMapper.map(100f,v,s))
        }
    }
    @Test fun invalidStoredPreferencesAreSanitizedWithoutInvalidDenominators() {
        assertEquals(AdaptivePedalSettings(),AdaptivePedalSettings.from(Float.NaN,Float.POSITIVE_INFINITY,Float.NaN))
        val s=AdaptivePedalSettings.from(-1f,1000f,-5f)
        assertEquals(70f,s.travelDp,0f);assertEquals(65f,s.crossoverDp,0f);assertEquals(1f,s.exponent,0f)
        assertTrue(s.crossoverDp<s.travelDp)
    }
    @Test fun smallFluctuationsAroundCrossoverStayNeutralWithoutStateOrDelay() {
        for(s in listOf(AdaptivePedalSettings(),AdaptivePedalSettings(70f,15f,1f),AdaptivePedalSettings(70f,65f,2f))) {
            repeat(200) { i ->
                val jitter=if(i%2==0)1.9f else -1.9f
                assertEquals(PedalValues(),AdaptivePedalMapper.map(s.crossoverDp+jitter,120f,s))
            }
            assertEquals(PedalValues(0f,1f),AdaptivePedalMapper.map(s.travelDp,s.travelDp,s))
            assertEquals(PedalValues(1f,0f),AdaptivePedalMapper.map(0f,s.travelDp,s))
        }
    }
    @Test fun neutralBandEdgesAreContinuousAndBidirectional() {
        val s=AdaptivePedalSettings()
        assertEquals(PedalValues(),AdaptivePedalMapper.map(33f,120f,s))
        assertEquals(PedalValues(),AdaptivePedalMapper.map(37f,120f,s))
        val throttle=AdaptivePedalMapper.map(32.95f,120f,s)
        val brake=AdaptivePedalMapper.map(37.05f,120f,s)
        assertTrue(throttle.throttle>0f && throttle.throttle<.001f);assertEquals(0f,throttle.brake,0f)
        assertTrue(brake.brake>0f && brake.brake<.001f);assertEquals(0f,brake.throttle,0f)
    }
    @Test fun inwardSweepIsMonotonicThroughBothNeutralEdges() {
        for(s in listOf(AdaptivePedalSettings(),AdaptivePedalSettings(70f,65f,2f),AdaptivePedalSettings(170f,15f,1.5f))) {
            var previous=PedalValues(1f,0f)
            for(step in 0..800) {
                val p=AdaptivePedalMapper.map(step/4f,s.travelDp,s)
                assertTrue(p.throttle<=previous.throttle);assertTrue(p.brake>=previous.brake)
                assertFalse(p.throttle>0f && p.brake>0f);previous=p
            }
        }
    }
}
