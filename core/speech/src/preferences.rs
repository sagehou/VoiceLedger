use std::collections::BTreeSet;
use std::fs::{self, File, OpenOptions};
use std::io::{ErrorKind, Read, Write};
use std::path::Path;

use serde::{Deserialize, Serialize};
use voiceledger_core::contracts::{LanguagePolicy, StableId};

use crate::remote::{self, Provider};
use crate::{Error, Result};

const PATH: &str = "preferences.v1.json";
const MAX_BYTES: usize = 112 * 1024;
const PROFILE_LIMIT: usize = 8;

#[derive(Clone, Copy, Default, Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
enum CaptureMode {
    #[default]
    Mic,
    System,
    Both,
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(default, deny_unknown_fields)]
struct RecordingDefaults {
    source_mode: CaptureMode,
    microphone_id: Option<String>,
    system_id: Option<String>,
    live_transcription: bool,
    language: LanguagePolicy,
    live_translation: bool,
    live_model_id: Option<String>,
}

impl Default for RecordingDefaults {
    fn default() -> Self {
        Self {
            source_mode: CaptureMode::Mic,
            microphone_id: None,
            system_id: None,
            live_transcription: false,
            language: LanguagePolicy::Auto,
            live_translation: false,
            live_model_id: None,
        }
    }
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct ServiceProfile {
    id: StableId,
    name: String,
    provider: String,
    base_url: Option<String>,
    protected_key: Option<String>,
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct ModelDefault {
    service_id: StableId,
    model_id: String,
}

#[derive(Clone, Default, Deserialize, Serialize)]
#[serde(default, deny_unknown_fields)]
pub(crate) struct Preferences {
    revision: u64,
    recording: RecordingDefaults,
    services: Vec<ServiceProfile>,
    transcription: Option<ModelDefault>,
    summary: Option<ModelDefault>,
}

impl Preferences {
    fn validate(&self) -> Result<()> {
        let recording = &self.recording;
        for endpoint in [&recording.microphone_id, &recording.system_id]
            .into_iter()
            .flatten()
        {
            if endpoint.is_empty() || endpoint.len() > 2048 || endpoint.contains('\0') {
                return Err(Error::Invalid);
            }
        }
        if recording
            .live_model_id
            .as_deref()
            .is_some_and(|id| !remote::valid_model_id(id))
        {
            return Err(Error::Invalid);
        }
        if self.services.len() > PROFILE_LIMIT {
            return Err(Error::ExternalConfiguration);
        }
        let mut ids = BTreeSet::new();
        for service in &self.services {
            if service.name.trim().is_empty()
                || service.name.len() > 256
                || service.name.chars().any(char::is_control)
                || !ids.insert(&service.id)
            {
                return Err(Error::ExternalConfiguration);
            }
            let provider = remote::provider(&remote::PROVIDERS, &service.provider)?;
            let (url, _) = provider.address(service.base_url.as_deref())?;
            if service.base_url.as_deref().is_some_and(|base| base != url) {
                return Err(Error::ExternalConfiguration);
            }
            if let Some(key) = &service.protected_key
                && (key.is_empty()
                    || key.len() > 8192
                    || !key.bytes().all(|byte| {
                        byte.is_ascii_alphanumeric() || matches!(byte, b'+' | b'/' | b'=')
                    }))
            {
                return Err(Error::ExternalConfiguration);
            }
        }
        for target in [&self.transcription, &self.summary].into_iter().flatten() {
            if !ids.contains(&target.service_id) || !remote::valid_model_id(&target.model_id) {
                return Err(Error::ExternalConfiguration);
            }
        }
        Ok(())
    }
}

#[derive(Serialize)]
struct Snapshot {
    preferences: Preferences,
    external_transcription_providers: &'static [Provider],
    summary_providers: &'static [Provider],
    service_limit: usize,
}

fn encode(preferences: Preferences) -> Result<Vec<u8>> {
    Ok(serde_json::to_vec(&Snapshot {
        preferences,
        external_transcription_providers: &remote::PROVIDERS,
        summary_providers: &remote::SUMMARY_PROVIDERS,
        service_limit: PROFILE_LIMIT,
    })?)
}

fn load(directory: &Path) -> Result<Preferences> {
    let file = match File::open(directory.join(PATH)) {
        Ok(file) => file,
        Err(error) if error.kind() == ErrorKind::NotFound => return Ok(Preferences::default()),
        Err(error) => return Err(error.into()),
    };
    let mut bytes = Vec::new();
    file.take(MAX_BYTES as u64 + 1).read_to_end(&mut bytes)?;
    if bytes.len() > MAX_BYTES {
        return Err(Error::Storage);
    }
    let preferences: Preferences = serde_json::from_slice(&bytes).map_err(|_| Error::Storage)?;
    preferences.validate().map_err(|_| Error::Storage)?;
    Ok(preferences)
}

pub(crate) fn read(directory: &Path) -> Result<Vec<u8>> {
    encode(load(directory)?)
}

pub(crate) fn save(directory: &Path, updated: &Preferences) -> Result<Vec<u8>> {
    updated.validate()?;
    fs::create_dir_all(directory)?;
    let lock = OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(directory.join("preferences.lock"))?;
    lock.try_lock().map_err(|_| Error::Busy)?;
    if load(directory)?.revision != updated.revision {
        return Err(Error::RevisionConflict);
    }
    let mut updated = updated.clone();
    updated.revision = updated.revision.checked_add(1).ok_or(Error::Invalid)?;
    let bytes = serde_json::to_vec(&updated)?;
    if bytes.len() > MAX_BYTES {
        return Err(Error::ExternalConfiguration);
    }
    let temporary = directory.join("preferences.v1.pending");
    let result: Result<()> = (|| {
        let mut file = File::create(&temporary)?;
        file.write_all(&bytes)?;
        file.sync_all()?;
        drop(file);
        fs::rename(&temporary, directory.join(PATH))?;
        Ok(())
    })();
    if result.is_err() {
        let _ = fs::remove_file(temporary);
    }
    result?;
    encode(updated)
}
