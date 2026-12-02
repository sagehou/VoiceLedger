# Retire Whisper Tiny from local transcription

Status **Accepted**

After users reported slow and inaccurate Mandarin transcription on both clients, the paced synthetic comparison found that Windows SenseVoice ONNX reached a Mandarin final in 12.5 seconds with zero edits in 35 characters. Windows Whisper Tiny took 98.5 seconds with 21 edits. The Android emulator showed the first SenseVoice GGUF Q8_0 caption at 8.7 seconds. Whisper Tiny first showed text after recording ended and failed to finish draining within the test window. These are hosted measurements. Physical latency and accuracy remain **BLOCKED**. [Comparison run](https://github.com/sagehou/VoiceLedger/actions/runs/46794916502) · [Issue #18](https://github.com/sagehou/VoiceLedger/issues/18)

Remove the Whisper Tiny catalog entry and native adapter from Windows and Android. SenseVoice Small ONNX INT8 becomes the sole Windows local ASR model. Android defaults to SenseVoice Small GGUF Q8_0 and keeps ONNX INT8, GGUF Q6_K and Nemotron available. The SenseVoice downloads are approximately 240 MB on Windows and 253 MB for Android Q8_0. Users download a model explicitly and can record with local ASR disabled. The existing runtime, memory and storage checks govern loading. [Model catalog](../engineering/MODEL-CATALOG.md)

On upgrade, resolve a missing or retired live-model preference to the platform default. The next Settings save writes that model ID. Retain valid Android selections. Previously downloaded files, recordings and transcript revisions stay on disk. A new run with a supported model can add revisions using the original audio. Existing transcript provenance records the old model version, runtime and digest. [Retired model metadata](https://github.com/sagehou/VoiceLedger/blob/94b8f39fb98f809084ffd8bd8262892d96761c06/models/catalog-v1.json)

To roll back, use the previous client with its matching catalog and native adapter and select an available model in that version. Both versions use the same recording library and settings formats.
