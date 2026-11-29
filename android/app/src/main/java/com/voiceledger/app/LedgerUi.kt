package com.voiceledger.app

import android.content.Intent
import androidx.activity.ComponentActivity
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

private val Light = lightColorScheme(
    primary = Color(0xFF3656DB),
    onPrimary = Color.White,
    primaryContainer = Color(0xFFE8EDFF),
    onPrimaryContainer = Color(0xFF2943A4),
    background = Color(0xFFF3F5FA),
    onBackground = Color(0xFF16223D),
    surface = Color.White,
    onSurface = Color(0xFF16223D),
    surfaceVariant = Color(0xFFE9EEF8),
    onSurfaceVariant = Color(0xFF505E78),
    surfaceContainer = Color(0xFFF5F7FC),
    surfaceContainerHigh = Color(0xFFEEF2FA),
    outline = Color(0xFF687795),
    outlineVariant = Color(0xFFD9E1EF),
    error = Color(0xFFB52A45),
)

private val Dark = darkColorScheme(
    primary = Color(0xFFAFC1FF),
    onPrimary = Color(0xFF162650),
    primaryContainer = Color(0xFF25386E),
    onPrimaryContainer = Color(0xFFDDE6FF),
    background = Color(0xFF111A2C),
    onBackground = Color(0xFFF1F4FF),
    surface = Color(0xFF192438),
    onSurface = Color(0xFFF1F4FF),
    surfaceVariant = Color(0xFF202E47),
    onSurfaceVariant = Color(0xFFC0CBE1),
    surfaceContainer = Color(0xFF202C41),
    surfaceContainerHigh = Color(0xFF26334D),
    outline = Color(0xFF8796B5),
    outlineVariant = Color(0xFF374761),
    error = Color(0xFFFFB2BE),
)

private val Type = Typography(
    headlineLarge = TextStyle(fontWeight = FontWeight.SemiBold, fontSize = 32.sp, lineHeight = 39.sp),
    titleLarge = TextStyle(fontWeight = FontWeight.SemiBold, fontSize = 21.sp, lineHeight = 28.sp),
    titleMedium = TextStyle(fontWeight = FontWeight.SemiBold, fontSize = 16.sp, lineHeight = 22.sp),
    bodyLarge = TextStyle(fontSize = 16.sp, lineHeight = 25.sp),
    bodyMedium = TextStyle(fontSize = 14.sp, lineHeight = 21.sp),
    labelMedium = TextStyle(fontWeight = FontWeight.Medium, fontSize = 12.sp, lineHeight = 16.sp),
)

@Composable
internal fun VoiceLedgerTheme(content: @Composable () -> Unit) {
    MaterialTheme(colorScheme = if (isSystemInDarkTheme()) Dark else Light, typography = Type, content = content)
}

internal enum class WorkspacePage(val label: Int) {
    Record(R.string.recording_page), Sessions(R.string.sessions), Settings(R.string.settings),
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
                    .padding(horizontal = 20.dp, vertical = 18.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp),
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
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = if (accent) MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.surface,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant),
    ) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp), content = content)
    }
}

@Composable
private fun WorkspaceNavigation(selected: WorkspacePage, enabled: Boolean, navigate: (WorkspacePage) -> Unit) {
    NavigationBar(
        containerColor = MaterialTheme.colorScheme.surface,
        tonalElevation = 0.dp,
    ) {
        WorkspacePage.entries.forEach { page ->
            NavigationBarItem(
                selected = selected == page,
                enabled = enabled,
                onClick = { if (page != selected) navigate(page) },
                label = { Text(stringResource(page.label)) },
                icon = { WorkspaceIcon(page, if (page == selected) MaterialTheme.colorScheme.onPrimaryContainer
                    else MaterialTheme.colorScheme.onSurfaceVariant) },
                colors = NavigationBarItemDefaults.colors(
                    indicatorColor = MaterialTheme.colorScheme.primaryContainer,
                    selectedTextColor = MaterialTheme.colorScheme.onSurface,
                    unselectedTextColor = MaterialTheme.colorScheme.onSurfaceVariant,
                ),
            )
        }
    }
}

@Composable
private fun WorkspaceIcon(page: WorkspacePage, color: Color) {
    Canvas(Modifier.size(22.dp)) {
        val unit = size.minDimension / 24f
        val width = 1.65f * unit
        fun point(x: Float, y: Float) = Offset(x * unit, y * unit)
        fun line(x1: Float, y1: Float, x2: Float, y2: Float) =
            drawLine(color, point(x1, y1), point(x2, y2), width, StrokeCap.Round)

        when (page) {
            WorkspacePage.Record -> {
                drawCircle(color, radius = 8.5f * unit, style = Stroke(width))
                drawCircle(color, radius = 3.8f * unit)
            }
            WorkspacePage.Sessions -> {
                drawRoundRect(color, topLeft = point(4f, 3f), size = Size(16f * unit, 18f * unit),
                    cornerRadius = CornerRadius(2f * unit), style = Stroke(width))
                line(8f, 8f, 16f, 8f)
                line(8f, 12f, 16f, 12f)
                line(8f, 16f, 13f, 16f)
            }
            WorkspacePage.Settings -> {
                line(4f, 7f, 20f, 7f)
                line(4f, 17f, 20f, 17f)
                line(9f, 4f, 9f, 10f)
                line(15f, 14f, 15f, 20f)
            }
        }
    }
}
