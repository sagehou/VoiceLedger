package com.voiceledger.app

import android.content.Intent
import android.os.Bundle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.voiceledger.app.core.AppPreferences
import com.voiceledger.app.core.CoreException
import com.voiceledger.app.core.ModelDefault
import com.voiceledger.app.core.PreferencesSnapshot
import com.voiceledger.app.core.PreferencesStore
import com.voiceledger.app.core.ProviderPreset
import com.voiceledger.app.core.ServiceProfile
import com.voiceledger.app.speech.LiveAsrModel
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

class SettingsActivity : LedgerActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        val store = PreferencesStore(applicationContext)
        setContent {
            var snapshot by remember { mutableStateOf<PreferencesSnapshot?>(null) }
            var failure by remember { mutableStateOf(false) }
            LaunchedEffect(Unit) {
                snapshot = withContext(Dispatchers.IO) { runCatching { store.read() }.getOrNull() }
                failure = snapshot == null
            }
            VoiceLedgerTheme {
                val loaded = snapshot
                if (loaded == null) {
                    LedgerPage(page = WorkspacePage.Settings, navigate = { openWorkspace(it) }) {
                        LedgerTitle(stringResource(R.string.settings))
                        Text(stringResource(if (failure) R.string.settings_load_error else R.string.settings_loading))
                    }
                } else SettingsForm(
                    loaded, store, navigate = { openWorkspace(it) },
                    appLanguage = AppLanguage.read(this@SettingsActivity),
                    applyLanguage = { AppLanguage.apply(this@SettingsActivity, it) },
                    openModels = { startActivity(Intent(this@SettingsActivity, ModelsActivity::class.java)) },
                    openSync = { startActivity(Intent(this@SettingsActivity, SyncPrivacyActivity::class.java)) },
                )
            }
        }
    }
}

@Composable
private fun SettingsForm(
    snapshot: PreferencesSnapshot,
    store: PreferencesStore,
    navigate: (WorkspacePage) -> Unit,
    appLanguage: AppLanguage,
    applyLanguage: (AppLanguage) -> Unit,
    openModels: () -> Unit,
    openSync: () -> Unit,
) {
    val scope = rememberCoroutineScope()
    var preferences by remember(snapshot) {
        val defaults = snapshot.preferences.recording
        val model = LiveAsrModel.fromId(defaults.liveModelId)
        mutableStateOf(snapshot.preferences.copy(recording = defaults.copy(liveModelId = model.id)))
    }
    var interfaceLanguage by remember(appLanguage) { mutableStateOf(appLanguage) }
    var saved by remember(snapshot) { mutableStateOf<AppPreferences?>(null) }
    var selectedService by remember { mutableStateOf(preferences.services.firstOrNull()?.id) }
    var editing by remember { mutableStateOf(false) }
    var editTarget by remember { mutableStateOf<ServiceProfile?>(null) }
    var saving by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<Int?>(null) }
    BackHandler(enabled = saving) {}
    val recording = preferences.recording
    val services = preferences.services
    val model = LiveAsrModel.fromId(recording.liveModelId)
    val footer: @Composable () -> Unit = {
        Surface(color = MaterialTheme.colorScheme.surface) {
            Column {
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                Column(Modifier.padding(horizontal = 20.dp, vertical = 7.dp)) {
                    error?.let { Text(stringResource(it), color = MaterialTheme.colorScheme.error) }
                    if (saved == preferences && error == null) Text(stringResource(R.string.settings_saved),
                        color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
                    Button(enabled = !saving, modifier = Modifier.fillMaxWidth(), shape = RoundedCornerShape(8.dp), onClick = {
                        saving = true
                        error = null
                        val updated = preferences
                        val locale = interfaceLanguage
                        scope.launch {
                            try {
                                val persisted = withContext(Dispatchers.IO) { store.save(updated) }
                                saved = persisted
                                preferences = persisted
                                if (locale != appLanguage) {
                                    try {
                                        applyLanguage(locale)
                                    } catch (_: Exception) {
                                        error = R.string.settings_language_save_error
                                    }
                                }
                            } catch (failure: CancellationException) {
                                throw failure
                            } catch (failure: CoreException) {
                                error = when (failure.code) {
                                    -39 -> R.string.settings_conflict
                                    -41 -> R.string.settings_invalid
                                    else -> R.string.settings_save_error
                                }
                            } catch (_: Exception) {
                                error = R.string.settings_save_error
                            } catch (_: LinkageError) {
                                error = R.string.settings_save_error
                            } finally { saving = false }
                        }
                    }) { Text(stringResource(if (saving) R.string.settings_saving else R.string.settings_save)) }
                }
            }
        }
    }
    LedgerPage(page = WorkspacePage.Settings, navigate = navigate, navigationEnabled = !saving, footer = footer) {
        LedgerTitle(stringResource(R.string.settings))
        LedgerPanel {
            LedgerSelect(
                label = stringResource(R.string.settings_interface_language),
                current = interfaceLanguage,
                choices = mapOf(
                    AppLanguage.System to stringResource(R.string.settings_language_system),
                    AppLanguage.SimplifiedChinese to "简体中文",
                    AppLanguage.English to "English",
                    AppLanguage.Japanese to "日本語",
                ),
                enabled = !saving,
            ) { interfaceLanguage = it }
        }
        LedgerPanel {
            LedgerSectionTitle(stringResource(R.string.settings_recording))
            RecordingOption(R.string.settings_live_transcription, recording.liveTranscription, !saving) {
                preferences = preferences.copy(recording = recording.copy(liveTranscription = it))
            }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            LiveModelPicker(model, enabled = !saving) {
                preferences = preferences.copy(recording = recording.copy(liveModelId = it.id))
            }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            LanguagePicker(recording.language, enabled = !saving, label = R.string.settings_language) {
                preferences = preferences.copy(recording = recording.copy(language = it))
            }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            RecordingOption(R.string.settings_live_translation, recording.liveTranslation, !saving) {
                preferences = preferences.copy(recording = recording.copy(liveTranslation = it))
            }
        }
        LedgerPanel {
            LedgerSectionTitle(stringResource(R.string.settings_external_models))
            val selected = services.firstOrNull { it.id == selectedService }
            if (services.isEmpty()) {
                Text(stringResource(R.string.settings_no_services))
            } else {
                ExternalChoice(stringResource(R.string.settings_services), selectedService, services.associate { it.id to it.name }, !saving) {
                    selectedService = it
                }
            }
            OutlinedButton(enabled = !saving && services.size < snapshot.serviceLimit, onClick = {
                editTarget = null
                editing = true
            }) { Text(stringResource(R.string.settings_add_service)) }
            if (selected != null) Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                TextButton(enabled = !saving, onClick = {
                    editTarget = selected
                    editing = true
                }) { Text(stringResource(R.string.settings_edit_service)) }
                TextButton(enabled = !saving, onClick = {
                    val remaining = services.filter { it.id != selected.id }
                    preferences = preferences.copy(
                        services = remaining,
                        transcription = preferences.transcription?.takeUnless { it.serviceId == selected.id },
                        summary = preferences.summary?.takeUnless { it.serviceId == selected.id },
                    )
                    selectedService = remaining.firstOrNull()?.id
                }) { Text(stringResource(R.string.settings_remove_service)) }
            }
            if (editing) {
                ServiceProfileDialog(snapshot.transcriptionProviders, editTarget, onDismiss = { editing = false }) { profile ->
                    val previous = editTarget
                    preferences = if (previous == null) preferences.copy(services = services + profile)
                    else preferences.copy(
                        services = services.map { if (it.id == profile.id) profile else it },
                        transcription = replaceProvider(preferences.transcription, previous, profile, snapshot.transcriptionProviders),
                        summary = replaceProvider(preferences.summary, previous, profile, snapshot.summaryProviders),
                    )
                    selectedService = profile.id
                    editing = false
                }
            }
        }
        if (services.isNotEmpty()) LedgerPanel {
            LedgerSectionTitle(stringResource(R.string.settings_default_models))
            ModelDefaultField(R.string.settings_transcription_default, preferences.transcription, services,
                snapshot.transcriptionProviders, !saving) { preferences = preferences.copy(transcription = it) }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            ModelDefaultField(R.string.settings_summary_default, preferences.summary, services,
                snapshot.summaryProviders, !saving) { preferences = preferences.copy(summary = it) }
        }
        LedgerPanel {
            LedgerSectionTitle(stringResource(R.string.settings_device))
            LedgerRow(stringResource(R.string.local_models), enabled = !saving, onClick = openModels)
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            LedgerRow(stringResource(R.string.sync_privacy), enabled = !saving, onClick = openSync)
        }
    }
}

@Composable
private fun ModelDefaultField(
    label: Int,
    current: ModelDefault?,
    services: List<ServiceProfile>,
    providers: List<ProviderPreset>,
    enabled: Boolean,
    save: (ModelDefault?) -> Unit,
) {
    if (services.isEmpty()) return
    Text(stringResource(label), style = MaterialTheme.typography.titleMedium)
    val choices = mapOf("" to stringResource(R.string.settings_choose_on_send)) + services.associate { it.id to it.name }
    ExternalChoice(stringResource(R.string.settings_service), current?.serviceId.orEmpty(), choices, enabled) { id ->
        val service = services.firstOrNull { it.id == id }
        save(service?.let { ModelDefault(id, providers.first { preset -> preset.id == it.provider }.modelId) })
    }
    if (current != null) OutlinedTextField(
        value = current.modelId,
        onValueChange = { if (it.length <= 192) save(current.copy(modelId = it)) },
        label = { Text(stringResource(R.string.external_model)) },
        modifier = Modifier.fillMaxWidth(), singleLine = true, enabled = enabled,
    )
}

private fun replaceProvider(
    target: ModelDefault?, old: ServiceProfile, updated: ServiceProfile, providers: List<ProviderPreset>,
): ModelDefault? = if (target != null && target.serviceId == updated.id && old.provider != updated.provider) {
    target.copy(modelId = providers.first { it.id == updated.provider }.modelId)
} else target
