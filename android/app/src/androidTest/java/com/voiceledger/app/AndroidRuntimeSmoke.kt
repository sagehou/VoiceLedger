package com.voiceledger.app

import android.accessibilityservice.AccessibilityServiceInfo
import android.app.Activity
import android.app.Instrumentation
import android.content.Intent
import android.graphics.Bitmap
import android.os.Bundle
import android.os.SystemClock
import android.view.accessibility.AccessibilityNodeInfo
import com.voiceledger.app.core.ModelDefault
import com.voiceledger.app.core.PreferencesStore
import com.voiceledger.app.core.ServiceKey
import com.voiceledger.app.core.ServiceProfile
import com.voiceledger.app.core.AudioLibrary
import com.voiceledger.app.core.CoreException
import com.voiceledger.app.core.DeviceProfiler
import com.voiceledger.app.core.NativeCore
import com.voiceledger.app.recording.CaptureEnd
import com.voiceledger.app.recording.CaptureTimeline
import com.voiceledger.app.recording.PACKET_FRAMES
import com.voiceledger.app.recording.RecordingManifest
import com.voiceledger.app.recording.RecordingPhase
import com.voiceledger.app.recording.RecordingService
import com.voiceledger.app.recording.RecordingStatusStore
import com.voiceledger.app.recording.SAMPLE_RATE
import com.voiceledger.app.recording.SECOND_NS
import com.voiceledger.app.recording.StopRequest
import com.voiceledger.app.recording.recoverLibrary
import com.voiceledger.app.speech.LiveAsrModel
import com.voiceledger.app.speech.LiveSpeech
import com.voiceledger.app.speech.LiveSpeechOptions
import com.voiceledger.app.speech.SpeechConnection
import com.voiceledger.app.speech.speechRequest
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.UUID
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import kotlin.concurrent.thread
import org.json.JSONArray
import org.json.JSONObject

class AndroidRuntimeSmoke : Instrumentation() {
    private var installModel: String? = null
    private var benchmarkModel: String? = null
    private var previewNote = false
    private var expectedLanguage: String? = null
    private var nextLanguage: String? = null

    override fun onCreate(arguments: Bundle?) {
        super.onCreate(arguments)
        installModel = arguments?.getString("install_model")
        benchmarkModel = arguments?.getString("benchmark_model")
        previewNote = arguments?.getString("preview_note") == "true"
        expectedLanguage = arguments?.getString("interface_language")
        nextLanguage = arguments?.getString("choose_language")
        start()
    }

    override fun onStart() {
        val result = Bundle()
        var stage = "recording"
        try {
            val app = targetContext
            val locale = expectedLanguage
            if (locale != null) {
                stage = "interface_language"
                verifyInterfaceLanguage(locale, checkNotNull(nextLanguage))
                result.putString(stage, "passed")
                finish(Activity.RESULT_OK, result)
                return
            }
            if (previewNote) {
                stage = "saved_note"
                verifySavedNote()
                result.putString(stage, "passed")
                finish(Activity.RESULT_OK, result)
                return
            }
            val id = installModel ?: benchmarkModel
            if (id != null) {
                val model = LiveAsrModel.entries.single { it.id == id }
                if (installModel != null) {
                    stage = "model_download"
                    DeviceProfiler.capture(app)
                    verifyModelDownload(model)
                } else {
                    stage = "live_asr"
                    val report = verifyLiveSpeech(model)
                    File(app.cacheDir, "asr-comparison.json").writeText(report.toString())
                }
                result.putString(stage, "passed")
                finish(Activity.RESULT_OK, result)
                return
            }
            verifyRecording()
            result.putString(stage, "passed")
            stage = "recording_pause_resume"
            verifyPauseAndResume()
            result.putString(stage, "passed")
            stage = "settings"
            verifySettings()
            result.putString(stage, "passed")
            stage = "workspace"
            verifyWorkspace()
            result.putString(stage, "passed")
            stage = "device_profile"
            DeviceProfiler.capture(app)
            val profile = JSONObject(File(app.noBackupFilesDir, "device-profile-v1.json").readText())
            check(profile.getString("platform") == "android" && profile.getString("abi") == "arm64-v8a")
            result.putString(stage, "passed")
            stage = "sensevoice_memory"
            val available = profile.getLong("available_memory_bytes")
            val systemReserve = profile.getLong("low_memory_threshold_bytes")
            val appReserve = profile.getLong("process_memory_bytes")
            val remaining = (available - systemReserve - appReserve).coerceAtLeast(0)
            val oldBudget = remaining / 10 * 3
            result.putString("sensevoice_memory_profile", JSONObject()
                .put("available_bytes", available)
                .put("system_reserve_bytes", systemReserve)
                .put("app_reserve_bytes", appReserve)
                .put("previous_budget_bytes", oldBudget)
                .put("post_reserve_bytes", remaining).toString())
            check(remaining > 0 && systemReserve > 0 && appReserve > 0) { "Missing memory reserves." }
            result.putString(stage, "passed")
            finish(Activity.RESULT_OK, result)
        } catch (error: Throwable) {
            result.putString("failure", "$stage: ${error.javaClass.simpleName}: ${error.message}")
            finish(Activity.RESULT_CANCELED, result)
        }
    }

    private fun verifySettings() {
        val app = targetContext
        val root = File(app.cacheDir, "settings-smoke-${java.util.UUID.randomUUID()}")
        val store = PreferencesStore(app, root)
        val original = store.read().preferences
        val address = "https://fixture.example/v1"
        val profile = ServiceProfile(java.util.UUID.randomUUID().toString(), "Loopback fixture", "custom", address)
        val synthetic = "fixture-" + "x".repeat(4088)
        val config = profile.copy(protectedKey = ServiceKey.protect(profile, address, synthetic))
        try {
            store.save(original.copy(
                recording = original.recording.copy(
                    language = "ja", liveTranscription = true, liveTranslation = true, liveModelId = LiveAsrModel.SenseVoiceGgufQ6.id,
                ),
                services = listOf(config),
                transcription = ModelDefault(config.id, "fixture-audio"),
                summary = ModelDefault(config.id, "fixture-text"),
            ))
            val restored = PreferencesStore(app, root).read().preferences
            check(restored.recording.language == "ja" && restored.recording.liveTranscription && restored.recording.liveTranslation)
            check(restored.recording.liveModelId == LiveAsrModel.SenseVoiceGgufQ6.id)
            check(restored.transcription == ModelDefault(config.id, "fixture-audio"))
            check(restored.summary == ModelDefault(config.id, "fixture-text"))
            val service = restored.services.single()
            check(ServiceKey.open(service, address) == synthetic)
            check(runCatching { ServiceKey.open(service, "https://other.example/v1") }.isFailure)
            val file = File(root, "preferences.v1.json")
            check(!file.readText().contains(synthetic))
            store.save(restored.copy(services = listOf(service.copy(protectedKey = null))))
            check(PreferencesStore(app, root).read().preferences.services.single().protectedKey == null)
        } finally {
            root.deleteRecursively()
        }
    }

    private fun verifyInterfaceLanguage(expected: String, next: String) {
        val app = targetContext
        fun selection(tag: String): AppLanguage = if (tag == "system") AppLanguage.System
            else AppLanguage.entries.single { it.tag == tag }

        check(AppLanguage.read(app) == selection(expected)) { "Interface language did not survive relaunch." }
        val (label, save, system, recording) = when (selection(expected)) {
            AppLanguage.SimplifiedChinese -> listOf("界面语言", "保存设置", "跟随系统", "开始录音")
            AppLanguage.Japanese -> listOf("表示言語", "設定を保存", "システムに従う", "録音を開始")
            else -> listOf("Interface language", "Save settings", "Follow system", "Start recording")
        }
        val liveModelLabel = when (selection(expected)) {
            AppLanguage.SimplifiedChinese -> "实时转写模型"
            AppLanguage.Japanese -> "リアルタイム文字起こしモデル"
            else -> "Live transcription model"
        }
        fun display(language: AppLanguage) = when (language) {
            AppLanguage.System -> system
            AppLanguage.SimplifiedChinese -> "简体中文"
            AppLanguage.English -> "English"
            AppLanguage.Japanese -> "日本語"
        }
        if (expected != "system") {
            captureScreen(Intent(app, MainActivity::class.java), "recording-$expected", recording)
        }

        val store = PreferencesStore(app)
        if (expected == "system") {
            val previous = store.read().preferences
            store.save(previous.copy(recording = previous.recording.copy(liveModelId = "whisper-tiny-multilingual-q5-1")))
        }
        val screen = startActivitySync(Intent(app, SettingsActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        try {
            val before = store.read().preferences.recording
            val initialModel = LiveAsrModel.fromId(before.liveModelId)
            awaitVisible(label, display(selection(expected)), save, liveModelLabel, app.getString(initialModel.label))
            if (expected != "system") saveScreenshot("settings-$expected")
            val selectedModel = if (expected == "zh-Hans") {
                val choice = LiveAsrModel.SenseVoiceGgufQ6
                clickLabel(liveModelLabel)
                clickLabel(app.getString(choice.label))
                awaitVisible(liveModelLabel, app.getString(choice.label))
                choice
            } else initialModel
            clickLabel(label)
            clickLabel(display(selection(next)))
            clickLabel(save)
            val deadline = SystemClock.elapsedRealtime() + 12_000
            while (AppLanguage.read(app) != selection(next) && SystemClock.elapsedRealtime() < deadline) {
                SystemClock.sleep(80)
            }
            check(AppLanguage.read(app) == selection(next)) { "Settings did not save the interface language." }
            val restored = store.read().preferences.recording
            check(restored == before.copy(liveModelId = selectedModel.id)) { "Settings did not save the selected live model." }
            if (expected == "system") {
                check(restored.liveModelId == LiveAsrModel.SenseVoiceGguf.id) {
                    "The retired preference did not migrate to SenseVoice Q8_0."
                }
            }
        } finally {
            runOnMainSync(screen::finish)
            waitForIdleSync()
        }
    }

    private fun awaitVisible(vararg labels: String) {
        val deadline = SystemClock.elapsedRealtime() + 12_000
        do {
            val root = uiAutomation.rootInActiveWindow
            if (labels.all { containsVisibleText(root, it) }) return
            SystemClock.sleep(80)
        } while (SystemClock.elapsedRealtime() < deadline)
        error("The localized screen did not show the expected controls.")
    }

    private fun clickLabel(label: String) {
        val deadline = SystemClock.elapsedRealtime() + 12_000
        do {
            val button = clickableWithText(uiAutomation.rootInActiveWindow, label)
            if (button?.performAction(AccessibilityNodeInfo.ACTION_CLICK) == true) return
            SystemClock.sleep(80)
        } while (SystemClock.elapsedRealtime() < deadline)
        error("Could not activate the localized control '$label'.")
    }

    private fun clickableWithText(node: AccessibilityNodeInfo?, label: String): AccessibilityNodeInfo? {
        if (node == null || !node.isVisibleToUser) return null
        if (node.isClickable && node.isEnabled && containsVisibleText(node, label)) return node
        for (index in 0 until node.childCount) {
            clickableWithText(node.getChild(index), label)?.let { return it }
        }
        return null
    }

    private fun verifyWorkspace() {
        val app = targetContext
        captureScreen(Intent(app, MainActivity::class.java), "recording", app.getString(R.string.start_recording))
        captureScreen(Intent(app, SettingsActivity::class.java), "settings", app.getString(R.string.settings_save))

        val recordings = File(app.filesDir, "recordings")
        val sessionId = writeSmokeRecording(recordings)
        val title = "Weekly planning"
        val summary = "The team agreed to review the draft on Thursday."
        savePreviewNote(sessionId, title, summary)
        AudioLibrary(recordings).use { library ->
            RecordingManifest(library) { _, _ -> }.use { manifest ->
                manifest.prepare(0)
                manifest.beginStream(0, null)
                check(manifest.finish(StopRequest(CaptureEnd.User, 20_000_000)).chunks == 0)
            }
        }
        val sessions = Intent(app, ModelsActivity::class.java).putExtra("sessions", true)
        captureScreen(Intent(sessions), "sessions", title, app.getString(R.string.no_saved_audio))
        captureScreen(sessions.putExtra("session_id", sessionId), "note", summary)
    }

    private fun verifySavedNote() {
        val app = targetContext
        fun query(action: JSONObject): String = NativeCore.speechRequest(speechRequest(app, action)).decodeToString()
        val history = JSONArray(query(JSONObject().put("op", "history")))
        val session = (0 until history.length()).map(history::getJSONObject).first { it.getBoolean("has_transcript") }
        val id = session.getString("id")
        val report = JSONObject(query(JSONObject().put("op", "transcript_page").put("session_id", id)))
        val firstLine = report.getJSONArray("lines").getJSONObject(0).getString("text")
        val summary = "Review the recorded sample and keep the original audio with the notes."
        savePreviewNote(id, "Studio review", summary)
        RecordingService.recoverOnLaunch(app)
        val note = Intent(app, ModelsActivity::class.java).putExtra("sessions", true).putExtra("session_id", id)
        captureScreen(note, "note", summary, firstLine)
    }

    private fun savePreviewNote(session: String, title: String, summary: String) {
        val app = targetContext
        NativeCore.speechRequest(speechRequest(app,
            JSONObject().put("op", "rename_session").put("session_id", session).put("text", title)))
        NativeCore.speechRequest(speechRequest(app, JSONObject().put("op", "save_summary")
            .put("session_id", session).put("expected_revision_id", JSONObject.NULL).put("text", summary)))
    }

    private fun captureScreen(intent: Intent, name: String, vararg expected: String) {
        val screen = startActivitySync(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        try {
            runOnMainSync { check(screen.actionBar == null) { "$name has a platform action bar." } }
            val automation = uiAutomation
            val deadline = SystemClock.elapsedRealtime() + 12_000
            do {
                val root = automation.rootInActiveWindow
                val hasContent = expected.all { containsVisibleText(root, it) }
                if (hasContent || SystemClock.elapsedRealtime() >= deadline) {
                    saveScreenshot(name)
                    check(hasContent) { "$name did not show the expected control or note." }
                    return
                }
                SystemClock.sleep(80)
            } while (true)
        } finally {
            runOnMainSync(screen::finish)
            waitForIdleSync()
        }
    }

    private fun saveScreenshot(name: String) {
        waitForIdleSync()
        val automation = uiAutomation
        automation.waitForIdle(250, 5_000)
        val image = checkNotNull(automation.takeScreenshot()) { "$name screenshot unavailable." }
        try {
            File(targetContext.cacheDir, "ui-$name.png").outputStream().use {
                check(image.compress(Bitmap.CompressFormat.PNG, 100, it))
            }
        } finally {
            image.recycle()
        }
    }

    private fun containsVisibleText(node: AccessibilityNodeInfo?, text: String): Boolean {
        if (node == null || !node.isVisibleToUser) return false
        if (node.text?.contains(text) == true || node.contentDescription?.contains(text) == true) return true
        return (0 until node.childCount).any { containsVisibleText(node.getChild(it), text) }
    }

    private fun verifyRecording() {
        val root = File(targetContext.cacheDir, "recording-smoke-${UUID.randomUUID()}")
        try {
            writeSmokeRecording(root)
            check(recoverLibrary(root).first?.chunks == 1) { "Committed audio missing after reopen." }
        } finally {
            root.deleteRecursively()
        }
    }

    private fun writeSmokeRecording(root: File): String = AudioLibrary(root).use { library ->
        val conflict = runCatching { AudioLibrary(root).close() }.exceptionOrNull()
        check(conflict is CoreException && conflict.code == -21) { "Expected a single recording writer." }
        RecordingManifest(library) { _, _ -> }.use { manifest ->
            manifest.prepare(0)
            manifest.beginStream(0, null)
            val time = CaptureTimeline(0).next(PACKET_FRAMES, 20_000_000, null)
            manifest.append(ShortArray(PACKET_FRAMES) { (it % 40 * 100).toShort() }, time)
            val saved = manifest.finish(StopRequest(CaptureEnd.User, time.endNs))
            check(saved.chunks == 1)
            manifest.sessionId
        }
    }

    private fun verifyPauseAndResume() {
        val root = File(targetContext.cacheDir, "recording-pause-${UUID.randomUUID()}")
        try {
            val samples = ShortArray(PACKET_FRAMES) { (it % 40 * 100).toShort() }
            val resumedAt = SECOND_NS
            val stoppedAt = 2 * SECOND_NS
            val sessionId = AudioLibrary(root).use { library ->
                RecordingManifest(library) { _, _ -> }.use { manifest ->
                    manifest.prepare(0)
                    manifest.beginStream(0, null)
                    val first = CaptureTimeline(0).next(PACKET_FRAMES, 20_000_000, null)
                    manifest.append(samples, first)
                    check(manifest.pause(first.endNs).chunks == 1)
                    manifest.beginStream(resumedAt, null)
                    val second = CaptureTimeline(resumedAt)
                        .next(PACKET_FRAMES, resumedAt + 20_000_000, null)
                    manifest.append(samples, second)
                    check(manifest.pause(second.endNs).chunks == 2)
                    check(manifest.finish(StopRequest(CaptureEnd.User, stoppedAt)).gaps == 0)
                    manifest.sessionId
                }
            }
            AudioLibrary(root).use { library ->
                fun read(command: String): ByteArray = requireNotNull(library.request(command))
                val history = JSONArray(read("""{"op":"history"}""").decodeToString())
                check(history.length() == 1)
                val track = history.getJSONObject(0)
                check(track.getString("session_id") == sessionId)
                check(track.getInt("committed_chunks") == 2)
                check(track.getInt("loss_intervals") == 0 && !track.getBoolean("interrupted_tail"))
                val trackId = track.getString("id")
                val timeline = JSONArray(read("""{"op":"timeline","track_id":"$trackId"}""").decodeToString())
                check(timeline.length() == 4)
                val firstPause = timeline.getJSONObject(1)
                check(firstPause.getString("cause") == "paused")
                check(firstPause.getLong("start_ns") == 20_000_000L)
                check(firstPause.getLong("end_ns") == resumedAt)
                val resumed = timeline.getJSONObject(2)
                check(resumed.getString("kind") == "audio" && resumed.getInt("source_epoch") == 1)
                val lastPause = timeline.getJSONObject(3)
                check(lastPause.getString("cause") == "paused" && lastPause.getLong("end_ns") == stoppedAt)
                val playback = read("""{"op":"seek","track_id":"$trackId","position_ns":$resumedAt}""")
                check(playback.size > Int.SIZE_BYTES + Long.SIZE_BYTES)
            }
        } finally {
            root.deleteRecursively()
        }
    }

    private fun verifyModelDownload(model: LiveAsrModel) {
        val app = targetContext
        fun query(op: String): JSONObject {
            val action = JSONObject().put("op", op)
            if (op == "live_model") action.put("model_id", model.id)
            return JSONObject(NativeCore.speechRequest(speechRequest(app, action)).decodeToString())
        }
        check(query("live_model").getString("status") == "not_installed") { "${model.id} already installed." }
        val choices = query("inspect").getJSONArray("models")
        val candidate = (0 until choices.length()).map(choices::getJSONObject).first { it.getString("id") == model.id }
        check(candidate.isNull("blocked_by")) { "${model.id} blocked by ${candidate.getString("blocked_by")}." }
        val action = JSONObject().put("op", "install").put("model_id", model.id).put("approved", true)
        val result = ArrayBlockingQueue<Int>(1)
        val downloaded = AtomicLong(0)
        val worker = SpeechConnection(app, speechRequest(app, action), { result.offer(it) }) { progress, _ ->
            if (progress != null && progress.isNotEmpty()) {
                downloaded.set(JSONObject(progress.decodeToString()).getLong("downloaded_bytes"))
            }
        }
        try {
            runOnMainSync(worker::bind)
            val deadline = SystemClock.elapsedRealtime() + 150_000
            var code: Int? = null
            while (code == null && SystemClock.elapsedRealtime() < deadline) {
                runOnMainSync(worker::poll)
                code = result.poll(250, TimeUnit.MILLISECONDS)
            }
            check(code == 0) { "${model.id} installation returned $code." }
            check(downloaded.get() > 0) { "${model.id} did not report downloaded bytes." }
        } finally {
            runOnMainSync(worker::close)
        }
        check(query("live_model").getString("status") == "installed")
    }

    private fun verifyLiveSpeech(model: LiveAsrModel): JSONObject {
        val app = targetContext
        val corpus = context.assets.open("live-speech-corpus.json").bufferedReader().use { JSONArray(it.readText()) }
        val clips = JSONArray()
        val stages = mutableMapOf<String, Long>()
        val timeline = CaptureTimeline(0)
        val packet = ShortArray(PACKET_FRAMES)
        val silence = ShortArray(SAMPLE_RATE * 2)
        var frames = 0L
        var committed = 0
        var firstCommitMs = -1L
        var firstFinalMs = -1L
        var maxCommitDelayMs = 0L
        val firstTextMs = AtomicLong(-1)
        val firstPartialMs = AtomicLong(-1)
        val observing = AtomicBoolean(true)
        val recordingRoot = File(app.filesDir, "recordings")
        val screen = startActivitySync(Intent(app, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        try {
            val readyBy = SystemClock.elapsedRealtime() + 5_000
            while (RecordingStatusStore.state.value.phase == RecordingPhase.Recovering &&
                SystemClock.elapsedRealtime() < readyBy) SystemClock.sleep(25)
            check(RecordingStatusStore.state.value.phase == RecordingPhase.Idle) { "Recording screen did not finish recovery." }
            val accessibility = uiAutomation
            accessibility.serviceInfo = accessibility.serviceInfo.apply {
                flags = flags or AccessibilityServiceInfo.FLAG_REPORT_VIEW_IDS
            }
            AudioLibrary(recordingRoot).use { library ->
                var origin = 0L
                RecordingManifest(library) { saved, throughNs ->
                    if (saved.chunks > committed) {
                        committed = saved.chunks
                        val elapsed = (SystemClock.elapsedRealtimeNanos() - origin) / 1_000_000
                        if (firstCommitMs < 0) firstCommitMs = elapsed
                        maxCommitDelayMs = maxOf(maxCommitDelayMs, elapsed - throughNs / 1_000_000)
                    }
                }.use { manifest ->
                    manifest.prepare(0)
                    manifest.beginStream(0, null)
                    origin = SystemClock.elapsedRealtimeNanos()
                    runOnMainSync {
                        RecordingStatusStore.update { it.copy(phase = RecordingPhase.Recording) }
                        LiveSpeech.reset()
                        LiveSpeech.start(app, manifest.sessionId, LiveSpeechOptions("auto", false, model))
                    }
                    val startedAt = origin
                    // Observe the Compose captions without putting UI queries on the audio writer.
                    thread(name = "Observe live captions", isDaemon = true) {
                        while (observing.get()) {
                            val state = LiveSpeech.state.value
                            if (state.lines.isNotEmpty() || state.partials.isNotEmpty()) {
                                val visible = mutableSetOf<String>()
                                collectVisibleCaptions(accessibility.rootInActiveWindow, visible)
                                val partial = LIVE_PARTIAL_TAG in visible
                                val elapsed = (SystemClock.elapsedRealtimeNanos() - startedAt) / 1_000_000
                                if (partial || LIVE_FINAL_TAG in visible) firstTextMs.compareAndSet(-1, elapsed)
                                if (partial) firstPartialMs.compareAndSet(-1, elapsed)
                                if (firstTextMs.get() >= 0 && (model != LiveAsrModel.Nemotron || partial)) break
                            }
                            SystemClock.sleep(80)
                        }
                    }
                    fun observe() {
                        val state = LiveSpeech.state.value
                        val elapsed = (SystemClock.elapsedRealtimeNanos() - origin) / 1_000_000
                        state.stage?.let { stages.putIfAbsent(it, elapsed) }
                        if (state.lines.isNotEmpty() || state.partials.isNotEmpty()) {
                            check(committed > 0) { "Text appeared before the first commit." }
                        }
                        if (firstFinalMs < 0 && state.lines.isNotEmpty()) firstFinalMs = elapsed
                    }
                    fun append(samples: ShortArray) {
                        for (offset in samples.indices step PACKET_FRAMES) {
                            val count = minOf(PACKET_FRAMES, samples.size - offset)
                            samples.copyInto(packet, endIndex = offset + count, startIndex = offset)
                            frames += count
                            val time = timeline.next(count, frames * SECOND_NS / SAMPLE_RATE, null)
                            val waitNs = origin + time.endNs - SystemClock.elapsedRealtimeNanos()
                            if (waitNs > 0) SystemClock.sleep((waitNs + 999_999) / 1_000_000)
                            manifest.append(packet, time)
                            val state = LiveSpeech.state.value
                            check(state.running) { "Worker exited during capture with ${state.result}; stage ${state.stage}." }
                            observe()
                        }
                    }
                    for (index in 0 until corpus.length()) {
                        val fixture = corpus.getJSONObject(index)
                        val file = fixture.getString("file")
                        val bytes = context.assets.open(file).use { it.readBytes() }
                        val floats = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN).asFloatBuffer()
                        check(floats.remaining() == fixture.getInt("frames"))
                        val samples = ShortArray(floats.remaining()) {
                            (floats.get() * 32768).toInt().coerceIn(-32768, 32767).toShort()
                        }
                        clips.put(JSONObject().put("file", file).put("start_ns", frames * SECOND_NS / SAMPLE_RATE))
                        append(samples)
                        append(silence)
                    }
                    val textDuringCapture = firstTextMs.get() >= firstCommitMs && firstCommitMs >= 0
                    val finalDuringCapture = firstFinalMs >= firstCommitMs && firstCommitMs >= 0
                    observing.set(false)
                    check(textDuringCapture) { "No visible text during recording." }
                    if (model == LiveAsrModel.Nemotron) {
                        check(firstPartialMs.get() >= firstCommitMs) { "No visible streaming partial during recording." }
                    }
                    check(finalDuringCapture) { "No final text during recording." }
                    val stop = SystemClock.elapsedRealtime()
                    val saved = manifest.finish(StopRequest(CaptureEnd.User, frames * SECOND_NS / SAMPLE_RATE))
                    check(saved.gaps == 0 && !saved.unknownTail) { "Paced capture lost audio." }
                    runOnMainSync(LiveSpeech::drain)
                    while (LiveSpeech.state.value.running && SystemClock.elapsedRealtime() - stop < 600_000) {
                        SystemClock.sleep(50)
                    }
                    val finished = LiveSpeech.state.value
                    val completedMs = SystemClock.elapsedRealtime() - stop
                    check(finished.result == 0) {
                        "Transcript result ${finished.result}, reason ${finished.reason}, processed ${finished.processedChunks} of ${saved.chunks} chunks."
                    }
                    val export = JSONObject().put("op", "export").put("session_id", manifest.sessionId).put("format", "json")
                    val transcript = JSONObject(NativeCore.speechRequest(speechRequest(app, export)).decodeToString())
                    return JSONObject().put("model", model.id)
                        .put("first_commit_ms", firstCommitMs)
                        .put("first_visible_text_ms", firstTextMs.get().takeIf { it >= 0 } ?: JSONObject.NULL)
                        .put("first_visible_partial_ms", firstPartialMs.get().takeIf { it >= 0 } ?: JSONObject.NULL)
                        .put("first_final_ms", firstFinalMs.takeIf { it >= 0 } ?: JSONObject.NULL)
                        .put("text_during_capture", textDuringCapture)
                        .put("final_during_capture", finalDuringCapture)
                        .put("stages_ms", JSONObject(stages))
                        .put("worker_result", finished.result ?: JSONObject.NULL)
                        .put("worker_reason", finished.reason?.takeIf { it.isNotBlank() } ?: JSONObject.NULL)
                        .put("completion_after_stop_ms", completedMs.takeIf { !finished.running } ?: JSONObject.NULL)
                        .put("max_commit_delay_ms", maxCommitDelayMs)
                        .put("committed_segments", saved.chunks)
                        .put("clips", clips)
                        .put("lines", transcript.getJSONArray("lines"))
                        .put("audio_ms", frames * 1000 / SAMPLE_RATE)
                }
            }
        } finally {
            observing.set(false)
            runOnMainSync {
                RecordingStatusStore.update { it.copy(phase = RecordingPhase.Idle) }
                LiveSpeech.reset()
                screen.finish()
            }
        }
    }

    private fun collectVisibleCaptions(node: AccessibilityNodeInfo?, captions: MutableSet<String>) {
        if (node == null || !node.isVisibleToUser) return
        val tag = node.viewIdResourceName
        if ((tag == LIVE_PARTIAL_TAG || tag == LIVE_FINAL_TAG) && !node.text.isNullOrBlank()) {
            captions.add(tag)
        }
        for (index in 0 until node.childCount) collectVisibleCaptions(node.getChild(index), captions)
    }
}
