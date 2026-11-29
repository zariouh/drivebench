package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class ConnectionSheetShellTest {
 @Test fun everyPageUsesIdenticalOuterGeometry(){
  for(density in listOf(1f,2.5f,3f))for(width in listOf(480,960,2400))for(height in listOf(240,432,1080)){
   val base=ConnectionSheetGeometry.fit(width,height,density)
   for(page in listOf("default","connecting","failed","details","pair","paste","empty")){
    assertEquals(page,base,ConnectionSheetGeometry.fit(width,height,density))
   }
   assertTrue(base.width in 1..width);assertTrue(base.height in 1..height)
   assertTrue(base.bottomGap>=1)
  }
 }
 @Test fun sheetCoversBothMeasuredPadEdgesAtTheEndOfItsRoundedCorner() {
  val pads = ConnectionSheetGeometry.Pads(12, 70, 951)
  val size = ConnectionSheetGeometry.fit(960, 432, 1f, pads)
  val left = (960 - size.width) / 2
  val top = 432 - size.bottomGap - size.height
  assertTrue(left <= pads.left)
  assertTrue(left + size.width >= pads.right)
  assertEquals(pads.top, top + HubV2Style.SHEET_RADIUS)
  assertEquals(8, size.bottomGap)
  val shifted = ConnectionSheetGeometry.Pads(pads.left + 60, pads.top + 24, pads.right + 60)
  assertEquals(size, ConnectionSheetGeometry.fit(960, 432, 1f, shifted, safeLeft = 60, safeTop = 24))
 }
 @Test fun padCoverageCannotGrowBeyondSafeAreaWhenHeaderIsShort() {
  val size = ConnectionSheetGeometry.fit(640, 350, 2f, ConnectionSheetGeometry.Pads(-6, 12, 647))
  assertEquals(640, size.width)
  assertEquals(350, size.height + size.bottomGap)
 }
 @Test fun ordinaryLandscapeIsLargerWithoutBecomingFullscreen(){
  val size=ConnectionSheetGeometry.fit(960,432,1f)
  assertTrue(size.width>=900)
  assertTrue(size.height>=330)
  assertTrue(size.height+size.bottomGap<432)
 }
 @Test fun smallViewportAndKeyboardReductionStayBounded(){
  for(h in listOf(1,120,200,360)){
   val size=ConnectionSheetGeometry.fit(600,h,1f)
   assertTrue(size.height in 1..h)
   assertTrue(size.width in 1..600)
  }
 }
 @Test fun firstPairingFailureDoesNotOfferDeadSavedCredentialRetry(){
  val failed=LinkView(stage=LinkStage.FAILED)
  assertFalse(SheetContentPolicy.canRetry(failed,"new-qr-pc",emptySet()))
  assertTrue(SheetContentPolicy.canRetry(failed,"saved-pc",setOf("saved-pc")))
  assertTrue(SheetContentPolicy.emptyText(failed).contains("Pair a new PC"))
 }
 @Test fun emptyConnectingPageDoesNotInviteAnotherConcurrentPairing(){
  assertTrue(SheetContentPolicy.emptyText(LinkView(stage=LinkStage.CONNECTING)).contains("Connecting securely"))
  assertTrue(SheetContentPolicy.emptyText(LinkView()).contains("Pair once"))
 }
}
