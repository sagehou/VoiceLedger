package com.voiceledger.app

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import com.voiceledger.app.core.PreferencesStore
import com.voiceledger.app.core.ProviderPreset
import com.voiceledger.app.core.ServiceKey
import com.voiceledger.app.core.ServiceProfile
import org.json.JSONArray
import org.json.JSONObject

@Composable
internal fun ExternalModelDialog(
    sessionId: String,
    presets: JSONArray,
    enabled: Boolean,
    onDismiss: () -> Unit,
    onSend: (JSONObject) -> Unit,
    tracks: List<JSONObject>? = null,
    sourceLanguage: String = "auto",
) {
    val summary = tracks == null
    val context = LocalContext.current
    val preferences = remember { PreferencesStore(context).readOrDefault() }
    val target = if (summary) preferences.summary else preferences.transcription
    val providers = remember(presets) { ProviderPreset.read(presets).associateBy(ProviderPreset::id) }
    val saved = preferences.services
    val choices = saved.associateBy(ServiceProfile::id)
    var selection by remember { mutableStateOf(target?.serviceId?.takeIf { it in choices } ?: providers.keys.first()) }
    val profile = choices[selection]
    val provider = providers.getValue(profile?.provider ?: selection)
    val custom = provider.id == "custom"
    val editableAddress = custom && profile == null
    var baseUrl by remember(selection) { mutableStateOf(profile?.baseUrl ?: provider.baseUrl) }
    var model by remember(selection) {
        mutableStateOf(target?.takeIf { it.serviceId == selection }?.modelId ?: provider.modelId)
    }
    var key by remember(selection) { mutableStateOf("") }
    var savedKeyUnavailable by remember(selection) { mutableStateOf(false) }
    var language by remember { mutableStateOf(sourceLanguage.takeUnless { it == "auto" }) }
    var trackId by remember { mutableStateOf(tracks?.firstOrNull()?.getString("id")) }
    val trackLabels = tracks.orEmpty().associate { track ->
        track.getString("id") to stringResource(
            if (track.getString("source") == "mic") R.string.model_mic else R.string.model_loopback,
        )
    }
    val serviceLabels = saved.associate { it.id to it.name } + providers.mapValues { (id, preset) ->
        val name = if (id == "custom") stringResource(R.string.external_custom) else preset.name
        if (saved.isNotEmpty()) stringResource(R.string.external_one_time, name) else name
    }
    val languages = mapOf(
        "zh" to stringResource(R.string.model_chinese),
        "en" to stringResource(R.string.model_english),
        "ja" to stringResource(R.string.model_japanese),
    )
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(if (summary) R.string.summary_generate else R.string.external_title)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Column(
                    Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    if (!summary) ExternalChoice(stringResource(R.string.external_track), trackId, trackLabels) { trackId = it }
                    ExternalChoice(stringResource(R.string.settings_service), selection, serviceLabels) { selection = it }
                    OutlinedTextField(
                        value = baseUrl,
                        onValueChange = {
                            if (editableAddress && it.length <= 2048) {
                                key = ""
                                baseUrl = it
                            }
                        },
                        modifier = Modifier.fillMaxWidth(),
                        label = { Text(stringResource(R.string.external_base_url)) },
                        singleLine = true,
                        readOnly = !editableAddress,
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                    )
                    OutlinedTextField(
                        value = model,
                        onValueChange = { if (it.length <= 192) model = it },
                        modifier = Modifier.fillMaxWidth(),
                        label = { Text(stringResource(R.string.external_model)) },
                        singleLine = true,
                    )
                    if (!summary) ExternalChoice(stringResource(R.string.external_language), language, languages) { language = it }
                    OutlinedTextField(
                        value = key,
                        onValueChange = { if (it.length <= 4096) key = it },
                        modifier = Modifier.fillMaxWidth(),
                        label = { Text(stringResource(when {
                            profile?.protectedKey != null -> R.string.external_saved_key
                            custom -> R.string.external_key_optional
                            else -> R.string.external_key
                        })) },
                        singleLine = true,
                        visualTransformation = PasswordVisualTransformation(),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                    )
                    if (savedKeyUnavailable) Text(stringResource(R.string.external_key_unavailable),
                        color = MaterialTheme.colorScheme.error)
                }
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
                Text(stringResource(if (summary) R.string.summary_disclosure else R.string.external_disclosure),
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        },
        confirmButton = {
            Button(
                enabled = enabled && (summary || (language != null && trackId != null)) && baseUrl.isNotBlank() && model.isNotBlank()
                    && (key.isNotBlank() || (!savedKeyUnavailable && (profile?.protectedKey != null || custom))),
                onClick = {
                    val address = baseUrl.trim().trimEnd('/')
                    val credential = if (key.isBlank() && profile?.protectedKey != null) {
                        try { ServiceKey.open(profile, address) }
                        catch (_: Exception) {
                            savedKeyUnavailable = true
                            return@Button
                        }
                    } else key.trim()
                    val settings = JSONObject()
                        .put("provider", provider.id)
                        .put("base_url", if (custom) address else JSONObject.NULL)
                        .put("model_id", model.trim())
                        .put("api_key", credential)
                    key = ""
                    val action = JSONObject().put("op", if (summary) "summarize" else "transcribe_external")
                        .put("session_id", sessionId).put("approved", true).put("settings", settings)
                    if (!summary) action.put("track_id", trackId).put("language", language)
                    onSend(action)
                },
            ) { Text(stringResource(if (summary) R.string.summary_send else R.string.external_send)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel_speech)) } },
    )
}

@Composable
internal fun ExternalChoice(
    label: String, value: String?, choices: Map<String, String>, enabled: Boolean = true, select: (String) -> Unit,
) {
    var expanded by remember { mutableStateOf(false) }
    Box(Modifier.fillMaxWidth()) {
        OutlinedButton(enabled = enabled, onClick = { expanded = true }, modifier = Modifier.fillMaxWidth()) {
            Text(value?.let(choices::get)?.let { stringResource(R.string.external_choice, label, it) } ?: label)
        }
        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            choices.forEach { (id, name) ->
                DropdownMenuItem(text = { Text(name) }, onClick = {
                    expanded = false
                    select(id)
                })
            }
        }
    }
}
