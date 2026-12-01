package dev.weave.ui.theme

import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color

// "Graphite & Tangerine": warm neutrals with one confident accent.
val Tangerine = Color(0xFFFF6B2C)
val TangerineDeep = Color(0xFFF2621F)
val Coral = Color(0xFFF04438)
val Graphite = Color(0xFF2B2B30)

/** Hero gradient when connected / offline. */
val LiveBrush = Brush.linearGradient(listOf(Color(0xFFFF8A3D), Coral))
val IdleBrush = Brush.linearGradient(listOf(Color(0xFF4A4A52), Color(0xFF2C2C33)))

val Online = Color(0xFF22C55E)
val Pending = Color(0xFFF5A524)
