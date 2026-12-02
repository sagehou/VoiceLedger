package com.voiceledger.app

import android.content.Intent
import androidx.activity.ComponentActivity
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

private val Light = lightColorScheme(
    primary = Color(0xFFA33926),
    onPrimary = Color.White,
    primaryContainer = Color(0xFFF3E3D7),
    onPrimaryContainer = Color(0xFF732D20),
    secondary = Color(0xFF575B4A),
    onSecondary = Color.White,
    secondaryContainer = Color(0xFFECE8DC),
    onSecondaryContainer = Color(0xFF39392D),
    background = Color(0xFFF6F3ED),
    onBackground = Color(0xFF26231F),
    surface = Color(0xFFFFFCF8),
    onSurface = Color(0xFF26231F),
    surfaceVariant = Color(0xFFEAE3D8),
    onSurfaceVariant = Color(0xFF665D52),
    surfaceContainer = Color(0xFFF1ECE3),
    surfaceContainerHigh = Color(0xFFEAE3D8),
    outline = Color(0xFF80766A),
    outlineVariant = Color(0xFFDFD8CC),
    error = Color(0xFFA22923),
)

private val Dark = darkColorScheme(
    primary = Color(0xFFFFB4A0),
    onPrimary = Color(0xFF48180B),
    primaryContainer = Color(0xFF52302A),
    onPrimaryContainer = Color(0xFFFFD9CE),
    secondary = Color(0xFFCACBB8),
    onSecondary = Color(0xFF333428),
    secondaryContainer = Color(0xFF404033),
    onSecondaryContainer = Color(0xFFE5E5D2),
    background = Color(0xFF211E1A),
    onBackground = Color(0xFFF5EEE4),
    surface = Color(0xFF2A2620),
    onSurface = Color(0xFFF5EEE4),
    surfaceVariant = Color(0xFF36312B),
    onSurfaceVariant = Color(0xFFCAC0B3),
    surfaceContainer = Color(0xFF302A24),
    surfaceContainerHigh = Color(0xFF3C352D),
    outline = Color(0xFF958B7F),
    outlineVariant = Color(0xFF4A4138),
    error = Color(0xFFFFB4A9),
)

private val Type = Typography(
    headlineLarge = TextStyle(fontFamily = FontFamily.Serif, fontSize = 36.sp, lineHeight = 43.sp),
    titleLarge = TextStyle(fontWeight = FontWeight.SemiBold, fontSize = 20.sp, lineHeight = 26.sp),
    titleMedium = TextStyle(fontWeight = FontWeight.SemiBold, fontSize = 16.sp, lineHeight = 22.sp),
    bodyLarge = TextStyle(fontSize = 16.sp, lineHeight = 25.sp),
    bodyMedium = TextStyle(fontSize = 14.sp, lineHeight = 21.sp),
    labelMedium = TextStyle(fontWeight = FontWeight.Medium, fontSize = 12.sp, lineHeight = 17.sp),
)

@Composable
internal fun VoiceLedgerTheme(content: @Composable () -> Unit) {
    MaterialTheme(colorScheme = if (isSystemInDarkTheme()) Dark else Light, typography = Type, content = content)
}

internal enum class WorkspacePage(val label: Int, val glyph: LedgerGlyph) {
    Record(R.string.recording_page, LedgerGlyph.Record),
    Sessions(R.string.sessions, LedgerGlyph.Note),
    Settings(R.string.settings, LedgerGlyph.Settings),
}

internal fun ComponentActivity.openWorkspace(page: WorkspacePage) {
    val intent = when (page) {
        WorkspacePage.Record -> Intent(this, MainActivity::class.java)
        WorkspacePage.Sessions -> Intent(this, ModelsActivity::class.java).putExtra("sessions", true)
        WorkspacePage.Settings -> Intent(this, SettingsActivity::class.java)
    }
    intent.addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
    startActivity(intent)
}

@Composable
internal fun LedgerPage(
    page: WorkspacePage? = null,
    navigate: (WorkspacePage) -> Unit = {},
    navigationEnabled: Boolean = true,
    scroll: ScrollState = rememberScrollState(),
    footer: (@Composable () -> Unit)? = null,
    content: @Composable ColumnScope.() -> Unit,
) {
    Scaffold(
        modifier = Modifier.imePadding(),
        containerColor = MaterialTheme.colorScheme.background,
        contentWindowInsets = WindowInsets.safeDrawing,
        bottomBar = {
            if (page != null || footer != null) Column {
                footer?.invoke()
                if (page != null) WorkspaceNavigation(page, navigationEnabled, navigate)
            }
        },
    ) { insets ->
        Box(
            Modifier.fillMaxSize().padding(insets).consumeWindowInsets(insets),
            contentAlignment = Alignment.TopCenter,
        ) {
            Column(
                Modifier.widthIn(max = 680.dp).fillMaxWidth().verticalScroll(scroll)
                    .padding(horizontal = 22.dp, vertical = 19.dp),
                verticalArrangement = Arrangement.spacedBy(18.dp),
                content = content,
            )
        }
    }
}

@Composable
internal fun LedgerTitle(text: String) {
    Text(text, Modifier.semantics { heading() }, style = MaterialTheme.typography.headlineLarge)
}

@Composable
internal fun LedgerSectionTitle(text: String) {
    Text(text, Modifier.semantics { heading() }, style = MaterialTheme.typography.titleLarge)
}

@Composable
internal fun LedgerPanel(accent: Boolean = false, content: @Composable ColumnScope.() -> Unit) {
    val rule = MaterialTheme.colorScheme.primary
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(8.dp),
        color = MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
    ) {
        Column(
            Modifier.drawBehind {
                if (accent) drawLine(rule, Offset(0f, 0f), Offset(0f, size.height), strokeWidth = 7.dp.toPx())
            }.padding(17.dp),
            verticalArrangement = Arrangement.spacedBy(9.dp),
            content = content,
        )
    }
}

@Composable
internal fun LedgerRow(
    label: String,
    onClick: () -> Unit,
    enabled: Boolean = true,
    value: String? = null,
    arrow: LedgerGlyph = LedgerGlyph.Next,
) {
    val palette = MaterialTheme.colorScheme
    val color = if (enabled) palette.onSurface else palette.onSurface.copy(alpha = 0.50f)
    Row(
        Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(enabled = enabled, role = Role.Button, onClick = onClick)
            .padding(vertical = 7.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
            Text(label, style = if (value == null) MaterialTheme.typography.bodyLarge else MaterialTheme.typography.labelMedium,
                color = if (value != null && enabled) palette.onSurfaceVariant else color)
            value?.let { Text(it, style = MaterialTheme.typography.bodyLarge, color = color) }
        }
        LedgerIcon(arrow, tint = color, size = 17.dp)
    }
}

@Composable
internal fun <T> LedgerSelect(label: String, current: T?, choices: Map<T, String>, enabled: Boolean, select: (T) -> Unit) {
    var open by remember { mutableStateOf(false) }
    Box(Modifier.fillMaxWidth()) {
        LedgerRow(label, onClick = { open = true }, enabled = enabled, value = current?.let(choices::get), arrow = LedgerGlyph.Down)
        DropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            choices.forEach { (choice, name) ->
                DropdownMenuItem(text = { Text(name) }, onClick = {
                    open = false
                    select(choice)
                })
            }
        }
    }
}

@Composable
private fun WorkspaceNavigation(selected: WorkspacePage, enabled: Boolean, navigate: (WorkspacePage) -> Unit) {
    Surface(color = MaterialTheme.colorScheme.surface) {
        Column {
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            Row(Modifier.fillMaxWidth().windowInsetsPadding(WindowInsets.navigationBars).selectableGroup()) {
                WorkspacePage.entries.forEach { page ->
                    val active = selected == page
                    val tint = if (active) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant
                    Column(
                        Modifier.weight(1f)
                            .selectable(selected = active, enabled = enabled, role = Role.Tab,
                                onClick = { if (!active) navigate(page) })
                            .padding(bottom = 9.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(3.dp),
                    ) {
                        Box(Modifier.width(24.dp).height(2.dp).background(if (active) tint else Color.Transparent))
                        LedgerIcon(page.glyph, tint = tint)
                        Text(stringResource(page.label), style = MaterialTheme.typography.labelMedium, color = tint)
                    }
                }
            }
        }
    }
}

internal enum class LedgerGlyph { Record, Note, Settings, Search, Next, Down, Back, Dot, Stop, Mic }

@Composable
internal fun LedgerIcon(
    glyph: LedgerGlyph,
    tint: Color = MaterialTheme.colorScheme.onSurfaceVariant,
    size: Dp = 22.dp,
) {
    Canvas(Modifier.size(size)) {
        val unit = this.size.minDimension / 24f
        val width = 1.7f * unit
        fun point(x: Float, y: Float) = Offset(x * unit, y * unit)
        fun line(x1: Float, y1: Float, x2: Float, y2: Float) =
            drawLine(tint, point(x1, y1), point(x2, y2), width, StrokeCap.Round)

        when (glyph) {
            LedgerGlyph.Record -> {
                drawCircle(tint, radius = 8.5f * unit, style = Stroke(width))
                drawCircle(tint, radius = 3.7f * unit)
            }
            LedgerGlyph.Dot -> drawCircle(tint, radius = 6f * unit)
            LedgerGlyph.Stop -> drawRoundRect(tint, topLeft = point(6f, 6f), size = Size(12f * unit, 12f * unit),
                cornerRadius = CornerRadius(2f * unit))
            LedgerGlyph.Note -> {
                drawRoundRect(tint, topLeft = point(4f, 3f), size = Size(16f * unit, 18f * unit),
                    cornerRadius = CornerRadius(2f * unit), style = Stroke(width))
                line(8f, 8f, 16f, 8f)
                line(8f, 12f, 16f, 12f)
                line(8f, 16f, 13f, 16f)
            }
            LedgerGlyph.Settings -> {
                line(4f, 7f, 20f, 7f)
                line(4f, 17f, 20f, 17f)
                line(9f, 4f, 9f, 10f)
                line(15f, 14f, 15f, 20f)
            }
            LedgerGlyph.Search -> {
                drawCircle(tint, radius = 5.7f * unit, center = point(10f, 10f), style = Stroke(width))
                line(14f, 14f, 20f, 20f)
            }
            LedgerGlyph.Mic -> {
                drawRoundRect(tint, topLeft = point(9f, 3f), size = Size(6f * unit, 12f * unit),
                    cornerRadius = CornerRadius(3f * unit), style = Stroke(width))
                val cradle = Path().apply {
                    moveTo(6f * unit, 11f * unit)
                    cubicTo(6f * unit, 21f * unit, 18f * unit, 21f * unit, 18f * unit, 11f * unit)
                }
                drawPath(cradle, tint, style = Stroke(width, cap = StrokeCap.Round))
                line(12f, 18f, 12f, 21f)
            }
            LedgerGlyph.Next -> { line(9f, 5f, 16f, 12f); line(16f, 12f, 9f, 19f) }
            LedgerGlyph.Down -> { line(5f, 9f, 12f, 16f); line(12f, 16f, 19f, 9f) }
            LedgerGlyph.Back -> { line(14f, 5f, 7f, 12f); line(7f, 12f, 14f, 19f) }
        }
    }
}
