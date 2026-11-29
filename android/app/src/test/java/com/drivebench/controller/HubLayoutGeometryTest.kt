package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class HubLayoutGeometryTest {
    @Test fun shortViewportsCannotMakeStatusAndPrimaryRegionsOverlap(){
        for(h in listOf(0,1,16,48,120,240,360))for(support in listOf(0,24,48,120,400))for(separated in listOf(false,true)){
            val s=HubLayoutGeometry.stack(h,support,2.625f,separated)
            assertTrue(s.primaryHeight>=0)
            assertTrue(s.supportTop in 0..h)
            assertTrue(s.dividerTop>=s.primaryHeight)
            assertTrue(s.dividerTop+s.dividerHeight<=s.supportTop)
            assertEquals(h-support.coerceIn(0,h),s.supportTop)
        }
    }
    @Test fun landscapeColumnsHaveRealDividerAndBalancedGutters(){
        val c=HubLayoutGeometry.columns(712,1f,1f)
        assertTrue(c.sideBySide)
        assertTrue(c.divider>0)
        assertTrue(c.gap>0)
        assertTrue(c.primary>c.rail)
        assertEquals(712,c.primary+c.rail+2*c.gap+c.divider)
    }
    @Test fun columnConstraintsRemainBoundedAtDisplayAndFontScales(){
        for(density in listOf(1f,2.625f,3f))for(font in listOf(1f,1.3f,1.5f,2f))for(widthDp in listOf(320,480,640,800,960)){
            val width=(widthDp*density).toInt()
            val c=HubLayoutGeometry.columns(width,density,font)
            assertTrue(c.primary in 1..width);assertTrue(c.rail in 1..width)
            if(c.sideBySide)assertEquals(width,c.primary+c.rail+2*c.gap+c.divider)
            else {assertEquals(width,c.primary);assertEquals(width,c.rail)}
        }
    }
    @Test fun scanButtonDoesNotStretchAcrossHalfOfLargeSheet(){
        val a=HubLayoutGeometry.actions(960,1f,1f)
        assertTrue(a.horizontal)
        assertEquals(192,a.scan)
        assertTrue(a.paste+a.scan+a.gap<960)
    }
    @Test fun actionGroupsFitWithoutClippingAcrossNarrowAndLargeFontViewports(){
        for(density in listOf(1f,2.625f,3f))for(font in listOf(1f,1.3f,1.5f,2f))for(widthDp in listOf(240,320,480,640,800,960)){
            val width=(widthDp*density).toInt()
            val a=HubLayoutGeometry.actions(width,density,font)
            assertTrue(a.scan in 1..width);assertTrue(a.paste in 1..width)
            if(a.horizontal)assertTrue(a.scan+a.paste+a.gap<=width)
            else assertTrue(a.scan<=a.paste)
        }
    }
    @Test fun largerFontsSwitchToStackedActionsInsteadOfSqueezingLabels(){
        assertTrue(HubLayoutGeometry.actions(712,1f,1f).horizontal)
        assertFalse(HubLayoutGeometry.actions(712,1f,1.5f).horizontal)
        assertFalse(HubLayoutGeometry.columns(600,1f,1.5f).sideBySide)
    }
}
