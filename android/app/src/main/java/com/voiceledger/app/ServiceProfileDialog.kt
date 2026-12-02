package com.voiceledger.app

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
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
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import com.voiceledger.app.core.ProviderPreset
import com.voiceledger.app.core.ServiceKey
import com.voiceledger.app.core.ServiceProfile
import java.util.UUID

@Composable
internal fun ServiceProfileDialog(
    providers: List<ProviderPreset>,
    previous: ServiceProfile?,
    onDismiss: () -> Unit,
    onSave: (ServiceProfile) -> Unit,
) {
    var name by remember { mutableStateOf(previous?.name.orEmpty()) }
    var providerId by remember { mutableStateOf(previous?.provider ?: providers.first().id) }
    val provider = providers.first { it.id == providerId }
    var address by remember { mutableStateOf(previous?.baseUrl.orEmpty()) }
    val base = if (providerId == "custom") address.trim().trimEnd('/') else provider.baseUrl
    var key by remember { mutableStateOf("") }
    var saveKey by remember { mutableStateOf(previous?.protectedKey != null) }
    var failed by remember { mutableStateOf(false) }
    val savedKey = previous?.takeIf {
        it.provider == providerId && (providerId != "custom" || it.baseUrl == base)
    }?.protectedKey

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(if (previous == null) R.string.settings_add_service else R.string.settings_edit_service)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                OutlinedTextField(
                    value = name, onValueChange = { if (it.length <= 64) name = it },
                    label = { Text(stringResource(R.string.settings_service_name)) }, singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )
                val labels = providers.associate { item ->
                    item.id to if (item.id == "custom") stringResource(R.string.external_custom) else item.name
                }
                ExternalChoice(stringResource(R.string.external_provider), providerId, labels) { id ->
                    if (id != providerId) {
                        key = ""
                        saveKey = id == previous?.provider && previous?.protectedKey != null
                        providerId = id
                    }
                }
                OutlinedTextField(
                    value = if (providerId == "custom") address else base,
                    onValueChange = {
                        if (providerId == "custom" && it.length <= 2048) {
                            key = ""
                            saveKey = it.trim().trimEnd('/') == previous?.baseUrl && previous?.protectedKey != null
                            address = it
                        }
                    },
                    label = { Text(stringResource(R.string.external_base_url)) }, singleLine = true,
                    readOnly = providerId != "custom", modifier = Modifier.fillMaxWidth(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                )
                RecordingOption(R.string.settings_store_key, saveKey) {
                    saveKey = it
                    if (!it) key = ""
                }
                if (saveKey) OutlinedTextField(
                    value = key, onValueChange = { if (it.length <= 4096) key = it },
                    label = { Text(stringResource(if (savedKey == null) R.string.external_key else R.string.settings_keep_key)) },
                    modifier = Modifier.fillMaxWidth(), singleLine = true,
                    visualTransformation = PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                )
                if (failed) Text(stringResource(R.string.settings_key_error), color = MaterialTheme.colorScheme.error)
            }
        },
        confirmButton = {
            TextButton(
                enabled = name.isNotBlank() && base.isNotBlank() &&
                    (!saveKey || ServiceKey.valid(key.trim()) || (key.isBlank() && savedKey != null)),
                onClick = {
                    val profile = ServiceProfile(previous?.id ?: UUID.randomUUID().toString(), name.trim(), providerId,
                        if (providerId == "custom") base else null)
                    val protected = try {
                        when {
                            !saveKey -> null
                            key.isBlank() -> savedKey
                            else -> ServiceKey.protect(profile, base, key.trim())
                        }
                    } catch (_: Exception) {
                        failed = true
                        return@TextButton
                    }
                    key = ""
                    onSave(profile.copy(protectedKey = protected))
                },
            ) { Text(stringResource(R.string.settings_save_service)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel_speech)) } },
    )
}
