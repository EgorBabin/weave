package dev.weave.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp

private val Light = lightColorScheme(
  primary = TangerineDeep,
  onPrimary = Color.White,
  primaryContainer = Color(0xFFFFE6D8),
  onPrimaryContainer = Color(0xFF5A1E00),
  secondary = Graphite,
  onSecondary = Color.White,
  secondaryContainer = Color(0xFFE9E7E2),
  onSecondaryContainer = Color(0xFF1C1C1F),
  tertiary = Coral,
  onTertiary = Color.White,
  background = Color(0xFFF4F2EE),
  onBackground = Color(0xFF16161A),
  surface = Color(0xFFF4F2EE),
  onSurface = Color(0xFF16161A),
  onSurfaceVariant = Color(0xFF6B6862),
  surfaceContainerLowest = Color.White,
  surfaceContainerLow = Color(0xFFFBFAF8),
  surfaceContainer = Color(0xFFFFFFFF),
  surfaceContainerHigh = Color(0xFFFFFFFF),
  surfaceContainerHighest = Color(0xFFECE9E3),
  outline = Color(0xFFB9B6AE),
  outlineVariant = Color(0xFFE3E0D9),
  errorContainer = Color(0xFFFFE4DE),
  onErrorContainer = Color(0xFF6A1A0E),
)

private val Dark = darkColorScheme(
  primary = Color(0xFFFF7A3D),
  onPrimary = Color(0xFF2A0E00),
  primaryContainer = Color(0xFF4A1F0A),
  onPrimaryContainer = Color(0xFFFFDCCB),
  secondary = Color(0xFFD6D3CD),
  onSecondary = Color(0xFF1C1C1F),
  secondaryContainer = Color(0xFF2C2C31),
  onSecondaryContainer = Color(0xFFE6E3DD),
  tertiary = Color(0xFFFF8A7E),
  background = Color(0xFF0F0F11),
  onBackground = Color(0xFFEDEBE7),
  surface = Color(0xFF0F0F11),
  onSurface = Color(0xFFEDEBE7),
  onSurfaceVariant = Color(0xFFA8A6A0),
  surfaceContainerLowest = Color(0xFF0A0A0B),
  surfaceContainerLow = Color(0xFF151518),
  surfaceContainer = Color(0xFF19191C),
  surfaceContainerHigh = Color(0xFF1C1C20),
  surfaceContainerHighest = Color(0xFF26262B),
  outline = Color(0xFF5E5C58),
  outlineVariant = Color(0xFF2E2E33),
  errorContainer = Color(0xFF4A1A12),
  onErrorContainer = Color(0xFFFFDAD3),
)

private val WeaveShapes = Shapes(
  small = RoundedCornerShape(12.dp),
  medium = RoundedCornerShape(18.dp),
  large = RoundedCornerShape(26.dp),
  extraLarge = RoundedCornerShape(32.dp),
)

@Composable
fun WeaveTheme(darkTheme: Boolean = isSystemInDarkTheme(), content: @Composable () -> Unit) {
  MaterialTheme(colorScheme = if (darkTheme) Dark else Light, typography = Typography, shapes = WeaveShapes, content = content)
}
