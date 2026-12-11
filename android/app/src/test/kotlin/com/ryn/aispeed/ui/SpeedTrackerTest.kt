package com.ryn.aispeed.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class SpeedTrackerTest {
    @Test
    fun `speed is measured from real byte changes and stalls to zero`() {
        val t = SpeedTracker()
        assertEquals(0.0, t.update("a", 0L, 0L, true), 0.0)
        // 1 MB in one second
        assertEquals(1_048_576.0, t.update("a", 1_048_576L, 1_000L, true), 1.0)
        // unchanged for 1 s: keep the last speed; after 5 s of silence it is zero
        assertTrue(t.update("a", 1_048_576L, 2_000L, true) > 0.0)
        assertEquals(0.0, t.update("a", 1_048_576L, 6_500L, true), 0.0)
    }

    @Test
    fun `inactive downloads report zero and formatters are readable`() {
        val t = SpeedTracker()
        t.update("a", 0L, 0L, true)
        assertEquals(0.0, t.update("a", 5_000_000L, 1_000L, false), 0.0)
        assertEquals("4.3 MB", Formatters.bytes(4_500_000L))
        assertEquals("512 B", Formatters.bytes(512L))
        assertEquals("00:01:05", Formatters.eta(65.0))
        assertEquals("—", Formatters.eta(Double.POSITIVE_INFINITY))
    }
}
