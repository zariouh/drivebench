package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class HapticOutputPolicyTest {
    @Test fun interactiveOnRestoresKnownWorkingTouchPathEvenWithMediaOff() {
        assertEquals(HapticOutputRoute.TOUCH,HapticOutputPolicy.select(35,HapticSystemState(mediaIntensity=0)))
    }
    @Test fun interactiveOffUsesPhysicalDetentRatherThanTheFailedMediaRoute() {
        assertEquals(HapticOutputRoute.PHYSICAL_DETENT,HapticOutputPolicy.select(35,HapticSystemState(touchEnabled=0,mediaIntensity=0)))
    }
    @Test fun zeroTouchIntensityAlsoSelectsIndependentDetent() {
        assertEquals(HapticOutputRoute.PHYSICAL_DETENT,HapticOutputPolicy.select(35,HapticSystemState(touchIntensity=0)))
    }
    @Test fun pre33UsesOnlySupportedAudioAttributePaths() {
        for(sdk in listOf(26,30,32)) {
            assertEquals(HapticOutputRoute.TOUCH,HapticOutputPolicy.select(sdk,HapticSystemState()))
            assertEquals(HapticOutputRoute.LEGACY_GAME,HapticOutputPolicy.select(sdk,HapticSystemState(touchEnabled=0)))
        }
    }
    @Test fun unsetAndPositiveIntensitiesKeepTheCompatibilityPath() {
        for(level in listOf(-1,1,2,3))
            assertEquals(HapticOutputRoute.TOUCH,HapticOutputPolicy.select(35,HapticSystemState(touchIntensity=level)))
    }
    @Test fun oneRequestCallsOnlyOneSelectedRouteWithNoDoublePulseFallback() {
        val calls=mutableListOf<HapticOutputRoute>();val driver=HapticOutputDispatcher { calls.add(it) }
        val result=driver.request(35,HapticSystemState(touchEnabled=0)) { true }
        assertTrue(result.returned);assertFalse(result.stale)
        assertEquals(listOf(HapticOutputRoute.PHYSICAL_DETENT),calls)
    }
    @Test fun anApiErrorIsVisibleAndDoesNotPermanentlyDisableTheNextRequest() {
        var attempts=0
        val driver=HapticOutputDispatcher { attempts++;if(attempts==1)throw SecurityException("temporary") }
        val first=driver.request(35,HapticSystemState()) { true }
        assertFalse(first.returned);assertEquals("SecurityException",first.error)
        val second=driver.request(35,HapticSystemState()) { true }
        assertTrue(second.returned);assertEquals(2,attempts)
    }
    @Test fun cancelledTokenNeverInvokesTheMotor() {
        var calls=0;val driver=HapticOutputDispatcher { calls++ }
        val result=driver.request(35,HapticSystemState()) { false }
        assertTrue(result.stale);assertFalse(result.returned);assertEquals(0,calls)
    }
    @Test fun policyChangeIsAppliedToTheNextRequestWithoutRestartOrDuplicateCall() {
        val calls=mutableListOf<HapticOutputRoute>();val driver=HapticOutputDispatcher { calls.add(it) }
        driver.request(35,HapticSystemState()) { true }
        driver.request(35,HapticSystemState(touchEnabled=0)) { true }
        driver.request(35,HapticSystemState()) { true }
        assertEquals(listOf(HapticOutputRoute.TOUCH,HapticOutputRoute.PHYSICAL_DETENT,HapticOutputRoute.TOUCH),calls)
    }
}
