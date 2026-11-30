package com.voiceledger.app

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.text.format.DateUtils
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Switch
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.testTag
import androidx.compose.ui.semantics.testTagsAsResourceId
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import com.voiceledger.app.core.AppPreferences
import com.voiceledger.app.core.NativeCore
import com.voiceledger.app.core.PreferencesStore
import com.voiceledger.app.core.RecordingDefaults
import com.voiceledger.app.recording.CaptureEnd
import com.voiceledger.app.recording.RecordingPhase
import com.voiceledger.app.recording.RecordingService
import com.voiceledger.app.recording.RecordingStatus
import com.voiceledger.app.recording.RecordingStatusStore
import com.voiceledger.app.recording.SECOND_NS
import com.voiceledger.app.speech.LiveAsrModel
import com.voiceledger.app.speech.LiveSpeech
import com.voiceledger.app.speech.LiveSpeechOptions
import com.voiceledger.app.speech.LiveSpeechStatus
import com.voiceledger.app.speech.speechRequest
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal const val LIVE_PARTIAL_TAG = "voiceledger_live_partial"
internal const val LIVE_FINAL_TAG = "voiceledger_live_final"

class MainActivity : ComponentActivity() {
    private var preferences by mutableStateOf(AppPreferences())
    private var startRequested = false
    private var pendingSpeech: LiveSpeechOptions? = null
    private var liveModels by mutableStateOf<Map<LiveAsrModel, String>>(emptyMap())
    private val microphonePermission =
        registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
            if (startRequested) {
                if (granted) allowNotificationsAndStart() else rejectStart(CaptureEnd.Permission)
            }
        }
    private val notificationPermission =
        registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
            if (startRequested) {
                if (granted) startIfVisible() else rejectStart(CaptureEnd.Notification)
            }
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        RecordingService.createChannel(this)
        RecordingService.recoverOnLaunch(this)
        setContent {
            val status by RecordingStatusStore.state.collectAsState()
            val liveSpeech by LiveSpeech.state.collectAsState()
            VoiceLedgerTheme {
                RecordingScreen(
                    status, liveSpeech, liveModels, preferences.recording, preferences.revision,
                    start = ::requestStart,
                    stop = { RecordingService.stop(this@MainActivity) },
                    pause = { RecordingService.pause(this@MainActivity) },
                    resume = {
                        if (lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) {
                            RecordingService.resume(this@MainActivity)
                        }
                    },
                    openNote = { sessionId ->
                        startActivity(Intent(this@MainActivity, ModelsActivity::class.java)
                            .putExtra("sessions", true).putExtra("session_id", sessionId))
                    },
                    navigate = { openWorkspace(it) },
                )
            }
        }
    }

    override fun onResume() {
        super.onResume()
        preferences = PreferencesStore(this).readOrDefault()
        lifecycleScope.launch {
            liveModels = withContext(Dispatchers.IO) {
                LiveAsrModel.entries.associateWith { model ->
                    runCatching {
                        val action = JSONObject().put("op", "live_model").put("model_id", model.id)
                        val request = speechRequest(applicationContext, action)
                        JSONObject(NativeCore.speechRequest(request).decodeToString()).getString("status")
                    }.getOrDefault("unavailable")
                }
            }
        }
    }

    private fun requestStart(speech: LiveSpeechOptions?) {
        if (startRequested || !lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) return
        startRequested = true
        pendingSpeech = speech
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            microphonePermission.launch(Manifest.permission.RECORD_AUDIO)
        } else {
            allowNotificationsAndStart()
        }
    }

    private fun allowNotificationsAndStart() {
        if (!lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) {
            startRequested = false
            pendingSpeech = null
            return
        }
        if (Build.VERSION.SDK_INT >= 33 &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            notificationPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
        } else {
            startIfVisible()
        }
    }

    private fun startIfVisible() {
        startRequested = false
        val speech = pendingSpeech
        pendingSpeech = null
        if (!lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) return
        when {
            checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED ->
                rejectStart(CaptureEnd.Permission)
            !RecordingService.notificationsEnabled(this) -> rejectStart(CaptureEnd.Notification)
            else -> RecordingService.start(this, speech)
        }
    }

    private fun rejectStart(failure: CaptureEnd) {
        startRequested = false
        pendingSpeech = null
        RecordingStatusStore.update {
            if (it.phase == RecordingPhase.Idle) it.copy(failure = failure) else it
        }
    }
}

@Composable
private fun RecordingScreen(
    status: RecordingStatus,
    speech: LiveSpeechStatus,
    liveModels: Map<LiveAsrModel, String>,
    defaults: RecordingDefaults,
    defaultsRevision: Long,
    start: (LiveSpeechOptions?) -> Unit,
    stop: () -> Unit,
    pause: () -> Unit,
    resume: () -> Unit,
    openNote: (String) -> Unit,
    navigate: (WorkspacePage) -> Unit,
) {
    var transcribe by rememberSaveable(defaultsRevision) { mutableStateOf(defaults.liveTranscription) }
    var language by rememberSaveable(defaultsRevision) { mutableStateOf(defaults.language) }
    var translate by rememberSaveable(defaultsRevision) { mutableStateOf(defaults.liveTranslation) }
    var model by rememberSaveable(defaultsRevision) {
        mutableStateOf(LiveAsrModel.entries.firstOrNull { it.id == defaults.liveModelId } ?: LiveAsrModel.Whisper)
    }
    val idle = status.phase == RecordingPhase.Idle
    LedgerPage(page = WorkspacePage.Record, navigate = navigate, footer = {
        RecordingTransport(
            status.phase, start = { start(if (transcribe) LiveSpeechOptions(language, translate, model) else null) },
            stop = stop, pause = pause, resume = resume,
        )
    }) {
        LedgerTitle(stringResource(R.string.recording_page))
        RecordingReadout(status)
        status.failure?.message()?.let {
            Text(stringResource(it), color = MaterialTheme.colorScheme.error)
        }
        if (status.thermal) Text(stringResource(R.string.thermal_pressure))
        if (status.lowMemory) Text(stringResource(R.string.memory_pressure))
        status.recovery?.takeIf { idle }?.let {
            Text(stringResource(R.string.recovery_report, it.interrupted, it.recoveredChunks,
                it.knownTailLossNs / 1_000_000, it.elapsedMs), color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (idle) status.saved?.sessionId?.let { sessionId ->
            LedgerRow(stringResource(R.string.note_open_saved), onClick = { openNote(sessionId) })
        }
        if (speech.running || speech.result != null || speech.lines.isNotEmpty() || speech.partials.isNotEmpty()) {
            LedgerPanel {
                LedgerSectionTitle(stringResource(R.string.live_transcript_section))
                LiveTranscript(speech)
            }
        }
        if (idle) LedgerPanel {
            LedgerSectionTitle(stringResource(R.string.recording_transcript_options))
            RecordingOption(R.string.live_transcription, transcribe) { transcribe = it }
            if (transcribe) {
                LiveModelPicker(model) { model = it }
                LanguagePicker(language, enabled = true) { language = it }
                RecordingOption(R.string.live_translate, translate) { translate = it }
                val modelStatus = when (liveModels[model]) {
                    "installed", null -> null
                    "not_installed" -> R.string.live_install
                    else -> R.string.live_worker_unavailable
                }
                modelStatus?.let { Text(stringResource(it), color = MaterialTheme.colorScheme.onSurfaceVariant) }
            }
        }
    }
}

@Composable
private fun RecordingReadout(status: RecordingStatus) {
    val palette = MaterialTheme.colorScheme
    val phase = status.phase
    val label = when (phase) {
        RecordingPhase.Recovering -> R.string.recovering_recordings
        RecordingPhase.Preparing -> R.string.preparing_recording
        RecordingPhase.Recording -> R.string.recording_in_progress
        RecordingPhase.Pausing -> R.string.pausing_recording
        RecordingPhase.Paused -> R.string.recording_paused
        RecordingPhase.Stopping -> R.string.saving_recording
        RecordingPhase.Idle -> R.string.recording_ready
    }
    val signal = when (phase) {
        RecordingPhase.Recording -> palette.primary
        RecordingPhase.Paused -> palette.onSecondaryContainer
        else -> palette.secondary
    }
    Surface(
        modifier = Modifier.fillMaxWidth(),
        color = palette.surfaceContainer,
        shape = RoundedCornerShape(8.dp),
    ) {
        Column(Modifier.padding(17.dp), verticalArrangement = Arrangement.spacedBy(13.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                LedgerIcon(LedgerGlyph.Mic, size = 18.dp)
                Text(stringResource(R.string.model_mic), style = MaterialTheme.typography.labelMedium,
                    color = palette.onSurfaceVariant)
            }
            HorizontalDivider(color = palette.outlineVariant)
            BoxWithConstraints(Modifier.fillMaxWidth().padding(vertical = 4.dp), contentAlignment = Alignment.Center) {
                val elapsed = DateUtils.formatElapsedTime(status.elapsedNs / SECOND_NS)
                val time = if (elapsed.length == 5) "00:$elapsed" else elapsed
                val fontScale = LocalDensity.current.fontScale
                val size = (maxWidth.value / (time.length * 0.62f) / fontScale).coerceIn(16f, 60f).sp
                Text(
                    time,
                    fontFamily = FontFamily.Monospace,
                    fontWeight = FontWeight.Light,
                    fontSize = size,
                    lineHeight = size * 1.15f,
                    maxLines = 1,
                )
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(7.dp)) {
                Surface(Modifier.size(7.dp), shape = CircleShape, color = signal) {}
                Text(stringResource(label), color = palette.onSurfaceVariant, style = MaterialTheme.typography.labelMedium)
            }
            status.saved?.let {
                if (it.chunks > 0) {
                    Text(stringResource(R.string.saved_audio, it.chunks, DateUtils.formatElapsedTime(it.throughNs / SECOND_NS)),
                        color = palette.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
                } else if (phase == RecordingPhase.Idle) {
                    Text(stringResource(R.string.no_saved_audio), color = palette.onSurfaceVariant)
                }
                if (it.gaps > 0) Text(stringResource(R.string.saved_gaps, it.gaps), color = palette.error)
                if (it.unknownTail) Text(stringResource(R.string.unknown_tail), color = palette.onSurfaceVariant)
            }
        }
    }
}

@Composable
private fun RecordingTransport(phase: RecordingPhase, start: () -> Unit, stop: () -> Unit, pause: () -> Unit, resume: () -> Unit) {
    if (phase == RecordingPhase.Recovering) return

    val idle = phase == RecordingPhase.Idle
    Surface(color = MaterialTheme.colorScheme.surface) {
        Column {
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            Row(
                Modifier.fillMaxWidth().padding(horizontal = 22.dp, vertical = 10.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp, Alignment.CenterHorizontally),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Button(
                    onClick = if (idle) start else stop,
                    enabled = phase != RecordingPhase.Stopping,
                    shape = RoundedCornerShape(8.dp),
                    contentPadding = PaddingValues(horizontal = 20.dp, vertical = 11.dp),
                ) {
                    LedgerIcon(if (idle) LedgerGlyph.Dot else LedgerGlyph.Stop,
                        tint = LocalContentColor.current, size = 19.dp)
                    Text(stringResource(if (idle) R.string.start_recording else R.string.stop_recording),
                        Modifier.padding(start = 7.dp))
                }
                if (phase == RecordingPhase.Recording || phase == RecordingPhase.Paused) {
                    val paused = phase == RecordingPhase.Paused
                    TextButton(onClick = if (paused) resume else pause) {
                        Text(stringResource(if (paused) R.string.resume_recording else R.string.pause_recording))
                    }
                }
            }
        }
    }
}

@Composable
internal fun LiveModelPicker(model: LiveAsrModel, enabled: Boolean = true, select: (LiveAsrModel) -> Unit) {
    LedgerSelect(stringResource(R.string.live_model), model,
        LiveAsrModel.entries.associateWith { stringResource(it.label) }, enabled, select)
}

@Composable
internal fun RecordingOption(label: Int, checked: Boolean, enabled: Boolean = true, onChange: (Boolean) -> Unit) {
    Row(
        modifier = Modifier.fillMaxWidth().toggleable(checked, enabled = enabled, role = Role.Switch, onValueChange = onChange)
            .padding(vertical = 5.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Text(stringResource(label), Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
        Switch(checked, onCheckedChange = null, enabled = enabled)
    }
}

@Composable
private fun LiveTranscript(status: LiveSpeechStatus) {
    val message = when {
        status.draining -> R.string.live_draining
        status.running -> when (status.stage) {
            "loading" -> R.string.live_loading
            "waiting_for_audio" -> R.string.live_waiting_audio
            "listening" -> if (status.lines.isEmpty() && status.partials.isEmpty()) R.string.live_listening else R.string.live_active
            else -> R.string.live_starting
        }
        status.result == null -> null
        status.result == 0 -> if (status.lines.isEmpty()) R.string.live_no_speech else R.string.live_complete
        status.result == -30 -> R.string.live_storage_error
        status.result == -31 -> R.string.live_worker_unavailable
        status.result == -32 -> R.string.speech_no_audio
        status.result == -33 -> R.string.live_install
        status.result == -34 -> R.string.live_blocked
        status.result == -36 -> R.string.speech_integrity
        status.result == -37 -> R.string.speech_busy
        status.result == -38 -> when (status.reason) {
            "memory_pressure" -> R.string.live_memory
            "thermal_pressure" -> R.string.live_thermal
            "battery_pressure" -> R.string.live_battery
            "storage_pressure" -> R.string.live_storage
            else -> R.string.live_resume
        }
        else -> R.string.live_resume
    }
    message?.let { Text(stringResource(it), color = MaterialTheme.colorScheme.onSurfaceVariant) }
    if (status.translationPending) Text(stringResource(R.string.live_translation_pending))
    for (line in status.partials + status.lines.asReversed()) {
        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
        Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
            Text(
                if (line.language.isEmpty()) stringResource(R.string.live_untagged_partial)
                else stringResource(
                    if (line.partial) R.string.live_partial else R.string.live_line,
                    stringResource(detectedLanguage(line.language)),
                ),
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Text(
                line.text,
                style = MaterialTheme.typography.bodyLarge,
                modifier = Modifier.semantics {
                    testTag = if (line.partial) LIVE_PARTIAL_TAG else LIVE_FINAL_TAG
                    testTagsAsResourceId = true
                },
                fontStyle = if (line.partial) FontStyle.Italic else null,
            )
            line.translation?.let {
                Text(stringResource(if (line.stale) R.string.live_stale_zh else R.string.live_zh, it))
            }
        }
    }
}

private fun CaptureEnd.message(): Int? = when (this) {
    CaptureEnd.Pause -> null
    CaptureEnd.User, CaptureEnd.Service -> R.string.service_interrupted
    CaptureEnd.Permission -> R.string.microphone_permission_required
    CaptureEnd.Notification -> R.string.recording_notifications_required
    CaptureEnd.Route -> R.string.microphone_route_changed
    CaptureEnd.Contention -> R.string.microphone_contended
    CaptureEnd.Input -> R.string.microphone_unavailable
    CaptureEnd.Backpressure -> R.string.recording_backpressure
    CaptureEnd.LowStorage -> R.string.recording_low_storage
    CaptureEnd.Storage -> R.string.recording_storage_error
}
