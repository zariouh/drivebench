package com.drivebench.controller

import java.nio.ByteBuffer
import org.junit.Assert.*
import org.junit.Test

class ScannerPlaneTest {
    @Test fun reusesOnlyMatchingStorageAndSkipsCameraPadding() {
        val plane = ScannerPlane()
        val input = ByteBuffer.allocateDirect(7).put(byteArrayOf(1,2,3,0,4,5,6))
        val first = plane.copy(input, 3, 2, 4, 1)
        assertArrayEquals(byteArrayOf(1,2,3,4,5,6), first)
        assertEquals(7, input.position())
        val next = ByteBuffer.wrap(ByteArray(11) { it.toByte() })
        assertSame(first, plane.copy(next, 3, 2, 6, 2))
        assertArrayEquals(byteArrayOf(0,2,4,6,8,10), first)
        assertArrayEquals(byteArrayOf(0,1), plane.copy(next, 2, 1, 2, 1))
    }
}
