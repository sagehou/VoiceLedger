package com.voiceledger.app.core

import android.content.Context
import android.util.Base64
import com.voiceledger.app.speech.speechRequest
import java.io.File
import org.json.JSONArray
import org.json.JSONObject

internal data class RecordingDefaults(
    val sourceMode: String = "mic",
    val microphoneId: String? = null,
    val systemId: String? = null,
    val liveTranscription: Boolean = false,
    val language: String = "auto",
    val liveTranslation: Boolean = false,
    val liveModelId: String? = null,
) {
    fun encode(): JSONObject = JSONObject()
        .put("source_mode", sourceMode)
        .put("microphone_id", microphoneId)
        .put("system_id", systemId)
        .put("live_transcription", liveTranscription)
        .put("language", language)
        .put("live_translation", liveTranslation)
        .put("live_model_id", liveModelId)

    companion object {
        fun read(json: JSONObject) = RecordingDefaults(
            json.getString("source_mode"), json.optionalString("microphone_id"), json.optionalString("system_id"),
            json.getBoolean("live_transcription"), json.getString("language"),
            json.getBoolean("live_translation"), json.optionalString("live_model_id"),
        )
    }
}

internal data class ServiceProfile(
    val id: String,
    val name: String,
    val provider: String,
    val baseUrl: String?,
    val protectedKey: String? = null,
) {
    fun encode(): JSONObject = JSONObject().put("id", id).put("name", name).put("provider", provider)
        .put("base_url", baseUrl).put("protected_key", protectedKey)

    companion object {
        fun read(json: JSONObject) = ServiceProfile(json.getString("id"), json.getString("name"), json.getString("provider"),
            json.optionalString("base_url"), json.optionalString("protected_key"))
    }
}

internal data class ModelDefault(val serviceId: String, val modelId: String) {
    fun encode(): JSONObject = JSONObject().put("service_id", serviceId).put("model_id", modelId.trim())

    companion object {
        fun read(json: JSONObject) = ModelDefault(json.getString("service_id"), json.getString("model_id"))
    }
}

internal data class ProviderPreset(val id: String, val name: String, val baseUrl: String, val modelId: String) {
    companion object {
        fun read(list: JSONArray): List<ProviderPreset> = List(list.length()) { index ->
            val json = list.getJSONObject(index)
            ProviderPreset(json.getString("id"), json.getString("name"), json.getString("base_url"), json.getString("model_id"))
        }
    }
}

internal data class AppPreferences(
    val revision: Long = 0,
    val recording: RecordingDefaults = RecordingDefaults(),
    val services: List<ServiceProfile> = emptyList(),
    val transcription: ModelDefault? = null,
    val summary: ModelDefault? = null,
) {
    fun encode(): JSONObject = JSONObject().put("revision", revision).put("recording", recording.encode())
        .put("services", JSONArray(services.map(ServiceProfile::encode)))
        .put("transcription", transcription?.encode()).put("summary", summary?.encode())

    companion object {
        fun read(json: JSONObject): AppPreferences {
            val services = json.getJSONArray("services")
            return AppPreferences(
                json.getLong("revision"), RecordingDefaults.read(json.getJSONObject("recording")),
                List(services.length()) { ServiceProfile.read(services.getJSONObject(it)) },
                json.optJSONObject("transcription")?.let { ModelDefault.read(it) },
                json.optJSONObject("summary")?.let { ModelDefault.read(it) },
            )
        }
    }
}

internal data class PreferencesSnapshot(
    val preferences: AppPreferences,
    val transcriptionProviders: List<ProviderPreset>,
    val summaryProviders: List<ProviderPreset>,
    val serviceLimit: Int,
)

internal class PreferencesStore(private val context: Context, private val directory: File = context.noBackupFilesDir) {
    fun read(): PreferencesSnapshot = request(JSONObject().put("op", "preferences"))

    fun readOrDefault(): AppPreferences = runCatching { read().preferences }.getOrDefault(AppPreferences())

    fun save(preferences: AppPreferences): AppPreferences =
        request(JSONObject().put("op", "save_preferences").put("preferences", preferences.encode())).preferences

    private fun request(action: JSONObject): PreferencesSnapshot {
        val result = JSONObject(NativeCore.speechRequest(speechRequest(context, action, directory)).decodeToString())
        return PreferencesSnapshot(
            AppPreferences.read(result.getJSONObject("preferences")),
            ProviderPreset.read(result.getJSONArray("external_transcription_providers")),
            ProviderPreset.read(result.getJSONArray("summary_providers")),
            result.getInt("service_limit"),
        )
    }
}

internal object ServiceKey {
    fun valid(text: String): Boolean = text.length in 1..4096 && text.all { it in '!'..'~' }

    fun protect(profile: ServiceProfile, address: String, key: String): String {
        require(valid(key))
        val plain = key.encodeToByteArray()
        try {
            val cipher = VaultKeyProtection.wrapServiceKey(plain, binding(profile, address))
            try { return Base64.encodeToString(cipher, Base64.NO_WRAP) } finally { cipher.fill(0) }
        } finally { plain.fill(0) }
    }

    fun open(profile: ServiceProfile, address: String): String? {
        val value = profile.protectedKey ?: return null
        val cipher = Base64.decode(value, Base64.NO_WRAP)
        try {
            val plain = VaultKeyProtection.unwrapServiceKey(cipher, binding(profile, address))
            try {
                require(plain.all { it.toInt() in 33..126 })
                return plain.decodeToString()
            } finally { plain.fill(0) }
        } finally { cipher.fill(0) }
    }

    private fun binding(profile: ServiceProfile, address: String): ByteArray =
        "VoiceLedger/service-key/v1\n${profile.id}\n${profile.provider}\n$address".encodeToByteArray()
}

internal fun JSONObject.optionalString(key: String): String? = if (isNull(key)) null else getString(key)
