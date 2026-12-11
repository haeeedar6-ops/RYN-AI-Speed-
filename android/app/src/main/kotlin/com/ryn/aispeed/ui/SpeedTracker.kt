package com.ryn.aispeed.ui

import java.util.Locale

/**
 * Measures real download speed from the byte counter that the engine checkpoints about once per second.
 * Speed is smoothed (50/50) and drops to zero when nothing moved for a few seconds.
 */
class SpeedTracker {
    private class Sample(var bytes: Long, var ticks: Long, var speed: Double)

    private val samples = HashMap<String, Sample>()

    fun update(id: String, bytes: Long, nowMs: Long, active: Boolean): Double {
        if (!active) {
            samples.remove(id)
            return 0.0
        }
        val sample = samples[id]
        if (sample == null) {
            samples[id] = Sample(bytes, nowMs, 0.0)
            return 0.0
        }
        if (bytes != sample.bytes) {
            val dt = nowMs - sample.ticks
            if (dt > 0 && bytes > sample.bytes) {
                val instant = (bytes - sample.bytes) * 1000.0 / dt
                sample.speed = if (sample.speed <= 0.0) instant else (sample.speed * 0.5) + (instant * 0.5)
            }
            sample.bytes = bytes
            sample.ticks = nowMs
        } else if (nowMs - sample.ticks > STALL_MS) {
            sample.speed = 0.0
        }
        return sample.speed
    }

    private companion object {
        const val STALL_MS = 4_000L
    }
}

object Formatters {
    fun bytes(value: Double): String {
        val units = listOf("B", "KB", "MB", "GB", "TB")
        var v = value
        var i = 0
        while (v >= 1024.0 && i < units.size - 1) {
            v /= 1024.0
            i++
        }
        val number = if (i == 0) String.format(Locale.US, "%.0f", v) else String.format(Locale.US, "%.1f", v)
        return "$number ${units[i]}"
    }

    fun bytes(value: Long): String = bytes(value.toDouble())

    fun eta(seconds: Double): String {
        if (seconds.isNaN() || seconds.isInfinite() || seconds > 99 * 3600) return "—"
        val total = seconds.toLong()
        return String.format(Locale.US, "%02d:%02d:%02d", total / 3600, (total % 3600) / 60, total % 60)
    }
}
