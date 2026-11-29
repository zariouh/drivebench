package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class HubSheetTest {
 @Test fun missingWifiMeansAdapterVisibilityNotRadioState(){
  assertEquals("Wi-Fi not visible to discovery · saved addresses kept",HubSheetPresentation.discovery("Connect to Wi-Fi · QR/manual reconnect remains available",0))
 }
 @Test fun broadWifiWordsDoNotInventNetworkFailure(){
  assertFalse(HubSheetPresentation.discovery("Wi-Fi changed",0).contains("unavailable"))
  assertEquals("Discovery unavailable · try saved address",HubSheetPresentation.discovery("Discovery restricted · Wi-Fi",0))
 }
 @Test fun searchingAndResolvedAdvertisementsAreDistinct(){
  assertEquals("Searching for computers…",HubSheetPresentation.discovery("Looking for local PCs…",0))
  assertEquals("Local discovery active",HubSheetPresentation.discovery("Tap a saved PC to reconnect",2))
 }
 @Test fun rightRailAdaptsToNarrowScreensAndFontScale(){
  assertTrue(HubSheetPresentation.sideActions(840f,1f))
  assertFalse(HubSheetPresentation.sideActions(560f,1f))
  assertFalse(HubSheetPresentation.sideActions(840f,1.6f))
 }
 @Test fun missingDiscoveryStillAllowsPinnedStoredAddress(){
  assertTrue(HubDirectory.canConnect(LinkView(),false,true))
  assertEquals(HubDirectory.Status.UNKNOWN, HubDirectory.status(LinkView(), false, false, false, false))
 }
 @Test fun expandedListLeavesCockpitContextWithinAvailableHeight(){
  for(height in listOf(1,200,360,900)){
   val limit=HubSheetPresentation.heightBudget(height,80)
   assertTrue(limit in 1..height)
   if(height>4)assertTrue(limit<height)
  }
 }
}
