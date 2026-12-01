package dev.weave.ui.theme

import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color

// "Aurora" palette: violet → magenta → coral on soft lavender (light) or deep night (dark).
val Violet = Color(0xFF6C4DFF)
val Magenta = Color(0xFFC04CFD)
val Coral = Color(0xFFFF6A88)
val Amber = Color(0xFFFFA24C)

val AuroraBrush = Brush.linearGradient(listOf(Violet, Magenta, Coral))
val IdleBrush = Brush.linearGradient(listOf(Color(0xFF8E8AA3), Color(0xFFB9B5CC)))

val Online = Color(0xFF2FD47A)
val Pending = Color(0xFFFFB020)
