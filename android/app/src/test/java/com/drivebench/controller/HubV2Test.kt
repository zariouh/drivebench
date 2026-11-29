package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class HubV2Test {
 @Test fun menuClampsAtEveryCornerAndLargeInsets(){
  for(w in listOf(480,640,960))for(h in listOf(240,360,432))for(x in listOf(0,w/2,w))for(y in listOf(0,h/2,h)){
   val mw=minOf(264,w-48);val mh=minOf(300,h-48)
   val p=HubMenuGeometry.place(w,h,x,y,mw,mh,24)
   assertTrue(p.x>=24 && p.x+mw<=w-24);assertTrue(p.y>=24 && p.y+mh<=h-24)
  }
 }
 @Test fun undiscoveredSavedPcIsNotClassifiedOfflineOrRevoked(){
  assertEquals(HubDirectory.Status.UNKNOWN, HubDirectory.status(LinkView(), false, false, false, false))
  assertTrue(HubDirectory.canConnect(LinkView(),false,true))
 }
 @Test fun unavailableAdvertisementCannotSupplyCredentialOrChangePin(){
  val saved=DiscoveredPc("a".repeat(64),"Saved","192.168.1.3",49174,true)
  val found=saved.copy(identity="b".repeat(64),name="Saved")
  assertEquals(listOf(saved),HubDirectory.computers(listOf(saved),listOf(found)))
 }
 @Test fun connectedAndPendingSessionsCannotSwitchPc(){
  assertFalse(HubDirectory.canConnect(LinkView(connected=true),false,true))
  assertEquals(HubDirectory.Status.UNKNOWN, HubDirectory.status(LinkView(connected=true), false, false, true, false))
  assertFalse(HubDirectory.canConnect(LinkView(stage=LinkStage.SECURING),false,true))
 }
 @Test fun compactSurfaceRespectsDensityFontsAndAvailableWidth(){
  for(available in listOf(1,200,480,960,2400))for(density in listOf(1f,2.5f,3f))for(scale in listOf(1f,1.3f,2f)){
   val width=HubMenuGeometry.panelWidth(available,density,scale)
   assertTrue(width in 1..available)
  }
  assertTrue(HubMenuGeometry.panelWidth(960,1f,1f)<960)
  assertTrue(HubMenuGeometry.panelWidth(960,1f,1.3f)>HubMenuGeometry.panelWidth(960,1f,1f))
 }
}
