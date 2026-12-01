package dev.weave.net

import org.junit.Assert.assertEquals
import org.junit.Test

class BackoffTest {
  @Test
  fun growsExponentiallyAndCaps() {
    val b = Backoff()
    assertEquals(listOf(1_000L, 2_000L, 4_000L, 8_000L, 16_000L, 30_000L, 30_000L), List(7) { b.next() })
  }

  @Test
  fun resetStartsOver() {
    val b = Backoff()
    repeat(5) { b.next() }
    b.reset()
    assertEquals(1_000L, b.next())
  }

  @Test
  fun neverOverflowsAfterManyAttempts() {
    val b = Backoff()
    repeat(100) { b.next() }
    assertEquals(30_000L, b.next())
  }
}
