package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class NeutralCrossingHapticsTest {
    private val h=NeutralCrossingHaptics()
    private val settings=AdaptivePedalSettings()
    private fun sample(x: Float,ms: Long,up: Float=120f,s: AdaptivePedalSettings=settings): Boolean {
        val p=AdaptivePedalMapper.map(x,up,s)
        return h.update(x,Controls(brake=p.brake,throttle=p.throttle),s,ms)
    }
    @Test fun requestedFourTransitionsRepeatDuringOneContact() {
        assertFalse(sample(0f,0))
        repeat(20) { i ->
            val t=100L+i*400
            assertTrue(sample(35f,t))       // throttle -> neutral
            assertFalse(sample(120f,t+100)) // neutral -> brake
            assertTrue(sample(35f,t+200))   // brake -> neutral
            assertFalse(sample(0f,t+300))   // neutral -> throttle
        }
    }
    @Test fun heldActiveAndNeutralPositionsNeverRepeatThePulse() {
        repeat(100) { assertFalse(sample(0f,it.toLong())) }
        assertTrue(sample(35f,100))
        repeat(200) { assertFalse(sample(35f,101L+it*20)) }
    }
    @Test fun edgeJitterCannotRearmEvenAfterCooldownExpires() {
        sample(0f,0);assertTrue(sample(33f,100))
        repeat(100) { i ->
            assertFalse(sample(if(i%2==0)32.6f else 33.2f,200L+i*20))
        }
        assertFalse(sample(37.4f,3000));assertFalse(sample(35f,3100))
        assertFalse(sample(38f,3200));assertTrue(sample(35f,3300))
    }
    @Test fun cooldownConsumesSuppressedCrossingsWithoutDelayedBurst() {
        sample(0f,0);assertTrue(sample(35f,100))
        assertFalse(sample(120f,110));assertFalse(sample(35f,120))
        assertFalse(sample(35f,200));assertFalse(sample(35f,500))
        assertFalse(sample(0f,600));assertTrue(sample(35f,660))
    }
    @Test fun cooldownHasASixtyMillisecondBoundary() {
        for(gap in listOf(59L,60L)) {
            val observer=NeutralCrossingHaptics()
            observer.update(0f,Controls(throttle=1f),settings,0)
            assertTrue(observer.update(35f,Controls(),settings,100))
            observer.update(120f,Controls(brake=1f),settings,110)
            assertEquals(gap==60L,observer.update(35f,Controls(),settings,100+gap))
        }
    }
    @Test fun fastSamplesCrossingTheWholeBandGenerateOneNotch() {
        sample(0f,0);assertTrue(sample(120f,100));assertFalse(sample(120f,101))
        assertTrue(sample(0f,200));assertFalse(sample(0f,201))
    }
    @Test fun downwardCoastIsSilentUntilTheRememberedSideCrossesTheCrossover() {
        sample(0f,0);assertFalse(sample(0f,100,up=0f))
        assertTrue(sample(35f,200,up=0f))
        sample(0f,300);assertTrue(sample(35f,400))
    }
    @Test fun resetAndAnInitialNeutralPositionAreSilent() {
        sample(0f,0);h.reset();assertFalse(sample(35f,100))
        sample(120f,200);h.reset();assertFalse(sample(35f,300))
    }
    @Test fun newContactsCannotBypassCooldownOrReplaySuppressedEdges() {
        sample(0f,0);assertTrue(sample(35f,100));h.reset()
        sample(0f,110);assertFalse(sample(35f,120));assertFalse(sample(35f,500))
        sample(0f,600);assertTrue(sample(35f,700))
    }
    @Test fun settingsChangesDoNotManufactureACrossing() {
        sample(0f,0)
        val other=settings.copy(crossoverDp=55f)
        assertFalse(sample(55f,100,s=other))
        sample(0f,200,s=other);assertTrue(sample(55f,300,s=other))
    }
    @Test fun invalidSamplesDisarmWithoutChangingAnyControls() {
        for(x in listOf(Float.NaN,Float.POSITIVE_INFINITY,Float.NEGATIVE_INFINITY)) {
            sample(0f,0);assertFalse(h.update(x,Controls(throttle=1f),settings,100))
            assertFalse(sample(35f,200))
        }
        for(p in listOf(Controls(throttle=Float.NaN),Controls(brake=2f),Controls(brake=1f,throttle=1f))) {
            sample(0f,300);assertFalse(h.update(35f,p,settings,400));assertFalse(sample(35f,500))
        }
    }
    @Test fun behaviorUsesCalibratedCrossoverAndTravel() {
        for((i,s) in listOf(AdaptivePedalSettings(70f,15f,1f),AdaptivePedalSettings(70f,65f,2f),AdaptivePedalSettings(170f,65f,1.5f)).withIndex()) {
            val t=1000L+i*1000
            h.reset();sample(0f,t,up=s.travelDp,s=s)
            assertTrue(sample(s.crossoverDp,t+100,up=s.travelDp,s=s))
            assertFalse(sample(s.travelDp,t+200,up=s.travelDp,s=s))
            assertTrue(sample(s.crossoverDp,t+300,up=s.travelDp,s=s))
        }
    }
}
