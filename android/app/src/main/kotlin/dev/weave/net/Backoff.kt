package dev.weave.net

/** Exponential reconnect delay: 1 s, 2 s, 4 s … capped at 30 s (ARCHITECTURE.md). */
class Backoff(private val initialMs: Long = 1_000, private val maxMs: Long = 30_000) {
  private var attempt = 0

  fun next(): Long {
    val delay = (initialMs shl attempt.coerceAtMost(16)).coerceAtMost(maxMs)
    attempt++
    return delay
  }

  fun reset() {
    attempt = 0
  }
}
