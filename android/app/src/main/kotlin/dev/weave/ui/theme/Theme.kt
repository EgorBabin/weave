package dev.weave.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

private val Light = lightColorScheme(
  primary = Violet,
  onPrimary = Color.White,
  primaryContainer = Color(0xFFE6E0FF),
  onPrimaryContainer = Color(0xFF22106B),
  secondary = Magenta,
  onSecondary = Color.White,
  secondaryContainer = Color(0xFFF6E2FF),
  onSecondaryContainer = Color(0xFF3B0A57),
  tertiary = Coral,
  onTertiary = Color.White,
  tertiaryContainer = Color(0xFFFFE1E7),
  onTertiaryContainer = Color(0xFF5C1022),
  background = Color(0xFFFAF8FF),
  onBackground = Color(0xFF17151F),
  surface = Color(0xFFFAF8FF),
  onSurface = Color(0xFF17151F),
  onSurfaceVariant = Color(0xFF5E5A6E),
  surfaceContainerLow = Color(0xFFF4F1FC),
  surfaceContainer = Color(0xFFEFEBFA),
  surfaceContainerHigh = Color(0xFFEAE5F8),
  surfaceContainerHighest = Color(0xFFE2DCF3),
  outline = Color(0xFF9D98AE),
  errorContainer = Color(0xFFFFE4E6),
  onErrorContainer = Color(0xFF6B0F1F),
)

private val Dark = darkColorScheme(
  primary = Color(0xFFB7A8FF),
  onPrimary = Color(0xFF250F7A),
  primaryContainer = Color(0xFF3B2A99),
  onPrimaryContainer = Color(0xFFE6E0FF),
  secondary = Color(0xFFE1A6FF),
  onSecondary = Color(0xFF450C66),
  secondaryContainer = Color(0xFF5E1F80),
  onSecondaryContainer = Color(0xFFF6E2FF),
  tertiary = Color(0xFFFF9EB1),
  onTertiary = Color(0xFF5C1022),
  tertiaryContainer = Color(0xFF7A2236),
  onTertiaryContainer = Color(0xFFFFE1E7),
  background = Color(0xFF0D0B14),
  onBackground = Color(0xFFEAE6F5),
  surface = Color(0xFF0D0B14),
  onSurface = Color(0xFFEAE6F5),
  onSurfaceVariant = Color(0xFFB4AFC6),
  surfaceContainerLow = Color(0xFF14121D),
  surfaceContainer = Color(0xFF191623),
  surfaceContainerHigh = Color(0xFF211E2D),
  surfaceContainerHighest = Color(0xFF2B2739),
  outline = Color(0xFF6F6A82),
  errorContainer = Color(0xFF4A1420),
  onErrorContainer = Color(0xFFFFD9DE),
)

@Composable
fun WeaveTheme(darkTheme: Boolean = isSystemInDarkTheme(), content: @Composable () -> Unit) {
  MaterialTheme(colorScheme = if (darkTheme) Dark else Light, typography = Typography, content = content)
}
