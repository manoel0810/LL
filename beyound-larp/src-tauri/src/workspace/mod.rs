use std::collections::BTreeMap;
use std::fs;
use std::path::{Path, PathBuf};

use anyhow::{Context, Result, ensure};
use regex::Regex;
use serde::{Deserialize, Serialize};

use crate::catalog::LoadedRuntimeV2;

#[derive(Debug, Clone)]
pub struct WorkspacePaths {
    pub root: PathBuf,
}

impl WorkspacePaths {
    pub fn from_root(root: PathBuf) -> Self {
        Self { root }
    }

    pub fn default_root() -> PathBuf {
        #[cfg(windows)]
        {
            if let Some(local) = std::env::var_os("LOCALAPPDATA") {
                return PathBuf::from(local).join("BeyoundLarp");
            }
        }
        #[cfg(not(windows))]
        {
            if let Some(xdg) = std::env::var_os("XDG_DATA_HOME") {
                return PathBuf::from(xdg).join("beyound-larp");
            }
            if let Some(home) = std::env::var_os("HOME") {
                return PathBuf::from(home).join(".local").join("share").join("beyound-larp");
            }
        }
        std::env::temp_dir().join("beyound-larp")
    }

    pub fn settings_file(&self) -> PathBuf {
        self.root.join("settings.json")
    }

    pub fn remote_catalog_dir(&self) -> PathBuf {
        self.root.join("catalog-remote")
    }

    pub fn user_catalog_dir(&self) -> PathBuf {
        self.root.join("catalog-user")
    }

    pub fn environments_dir(&self) -> PathBuf {
        self.root.join("environments")
    }

    pub fn environment_dir(&self, runtime_id: &str) -> PathBuf {
        self.environments_dir().join(runtime_id)
    }

    pub fn runtimes_dir(&self) -> PathBuf {
        self.root.join("runtimes")
    }

    pub fn staging_dir(&self) -> PathBuf {
        self.root.join("staging")
    }

    pub fn option_profiles_dir(&self, runtime_id: &str) -> PathBuf {
        self.root.join("profiles").join(runtime_id)
    }

    pub fn vault_dir(&self) -> PathBuf {
        self.root.join("vault")
    }

    pub fn vault_title_dir(&self, title_id: &str) -> PathBuf {
        self.vault_dir().join(title_id)
    }

    pub fn vault_profiles_dir(&self, title_id: &str) -> PathBuf {
        self.vault_title_dir(title_id).join("profiles")
    }

    pub fn vault_profile_saves_dir(&self, title_id: &str, profile: &str) -> PathBuf {
        self.vault_profiles_dir(title_id).join(profile).join("saves")
    }

    pub fn vault_backups_dir(&self, title_id: &str) -> PathBuf {
        self.vault_title_dir(title_id).join("backups")
    }

    pub fn vault_saves_dir(&self, title_id: &str) -> PathBuf {
        self.vault_profile_saves_dir(title_id, "default")
    }
}

#[derive(Debug, Clone, Copy, Default, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum SaveMode {
    #[default]
    Vault,
    Isolated,
}

#[derive(Debug, Clone, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct LocalInstallation {
    pub id: String,
    pub display_name: String,
    pub root_path: String,
    pub runtime_id: String,
    #[serde(default)]
    pub detected_version: Option<String>,
    #[serde(default)]
    pub managed: bool,
    #[serde(default)]
    pub channel_id: Option<String>,
}

fn default_save_profile() -> String {
    "default".to_owned()
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LauncherSettings {
    #[serde(default)]
    pub game_dir: Option<String>,
    #[serde(default)]
    pub active_installation_id: Option<String>,
    #[serde(default)]
    pub installations: Vec<LocalInstallation>,
    #[serde(default)]
    pub save_mode_by_runtime: BTreeMap<String, SaveMode>,
    #[serde(default)]
    pub use_fallback_by_runtime: BTreeMap<String, bool>,
    #[serde(default)]
    pub option_values_by_runtime: BTreeMap<String, BTreeMap<String, String>>,
    #[serde(default = "default_save_profile")]
    pub active_save_profile: String,
    #[serde(default)]
    pub ll_v1_migrated: bool,
}

impl Default for LauncherSettings {
    fn default() -> Self {
        Self {
            game_dir: None,
            active_installation_id: None,
            installations: Vec::new(),
            save_mode_by_runtime: BTreeMap::new(),
            use_fallback_by_runtime: BTreeMap::new(),
            option_values_by_runtime: BTreeMap::new(),
            active_save_profile: default_save_profile(),
            ll_v1_migrated: false,
        }
    }
}

impl LauncherSettings {
    pub fn load(paths: &WorkspacePaths) -> Result<Self> {
        let file = paths.settings_file();
        if !file.is_file() {
            return Ok(Self::default());
        }
        let bytes = fs::read(&file).with_context(|| format!("reading {}", file.display()))?;
        serde_json::from_slice(&bytes).with_context(|| format!("parsing {}", file.display()))
    }

    pub fn save(&self, paths: &WorkspacePaths) -> Result<()> {
        fs::create_dir_all(&paths.root)
            .with_context(|| format!("creating workspace dir {}", paths.root.display()))?;
        let file = paths.settings_file();
        let tmp = file.with_extension("json.tmp");
        let bytes = serde_json::to_vec_pretty(self).context("serializing settings")?;
        fs::write(&tmp, bytes).with_context(|| format!("writing {}", tmp.display()))?;
        fs::rename(&tmp, &file)
            .with_context(|| format!("replacing {}", file.display()))?;
        Ok(())
    }

    pub fn save_mode_for(&self, runtime_id: &str) -> SaveMode {
        self.save_mode_by_runtime
            .get(runtime_id)
            .copied()
            .unwrap_or(SaveMode::Vault)
    }

    pub fn use_fallback_for(&self, runtime_id: &str) -> bool {
        self.use_fallback_by_runtime
            .get(runtime_id)
            .copied()
            .unwrap_or(false)
    }

    pub fn option_values_for(&self, runtime_id: &str) -> BTreeMap<String, String> {
        self.option_values_by_runtime
            .get(runtime_id)
            .cloned()
            .unwrap_or_default()
    }

    pub fn active_installation(&self) -> Option<&LocalInstallation> {
        let id = self.active_installation_id.as_deref()?;
        self.installations.iter().find(|i| i.id == id)
    }
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct GameDirCheck {
    pub path: String,
    pub valid: bool,
    pub detected_executable: Option<String>,
    pub warning: Option<String>,
}

pub fn validate_game_dir(raw_path: &str) -> Result<GameDirCheck> {
    let trimmed = raw_path.trim();
    ensure!(!trimmed.is_empty(), "game directory cannot be empty");
    let path = Path::new(trimmed);
    ensure!(path.is_dir(), "directory '{}' does not exist", path.display());

    let preferred = ["Title.exe", "GTA6.exe"];
    for name in preferred {
        let candidate = path.join(name);
        if candidate.is_file() {
            return Ok(GameDirCheck {
                path: path.to_string_lossy().to_string(),
                valid: true,
                detected_executable: Some(candidate.to_string_lossy().to_string()),
                warning: None,
            });
        }
    }

    let first_exe = fs::read_dir(path).ok().and_then(|entries| {
        entries
            .filter_map(Result::ok)
            .map(|e| e.path())
            .find(|p| {
                p.is_file()
                    && p.extension()
                        .and_then(|ext| ext.to_str())
                        .is_some_and(|ext| ext.eq_ignore_ascii_case("exe"))
            })
    });

    let warning = if first_exe.is_none() {
        Some("no_executable_found".to_owned())
    } else {
        None
    };

    Ok(GameDirCheck {
        path: path.to_string_lossy().to_string(),
        valid: true,
        detected_executable: first_exe.map(|p| p.to_string_lossy().to_string()),
        warning,
    })
}

pub fn resolve_game_executable(game_dir: &Path) -> PathBuf {
    for name in ["Title.exe", "GTA6.exe"] {
        let candidate = game_dir.join(name);
        if candidate.is_file() {
            return candidate;
        }
    }
    if let Ok(entries) = fs::read_dir(game_dir)
        && let Some(exe) = entries
            .filter_map(Result::ok)
            .map(|e| e.path())
            .find(|p| {
                p.is_file()
                    && p.extension()
                        .and_then(|ext| ext.to_str())
                        .is_some_and(|ext| ext.eq_ignore_ascii_case("exe"))
            })
    {
        return exe;
    }
    game_dir.join("Title.exe")
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DetectedRuntime {
    pub runtime_id: String,
    pub detected_version: Option<String>,
}

pub fn detect_runtime_in_folder(folder: &Path, catalog: &[LoadedRuntimeV2]) -> Option<DetectedRuntime> {
    let mut candidates: Vec<&LoadedRuntimeV2> = catalog.iter().collect();
    candidates.sort_by(|a, b| {
        let pa = a.manifest.detection.as_ref().and_then(|d| d.priority).unwrap_or(0);
        let pb = b.manifest.detection.as_ref().and_then(|d| d.priority).unwrap_or(0);
        pb.cmp(&pa).then_with(|| a.manifest.id.cmp(&b.manifest.id))
    });

    let folder_name = folder
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or_default();
    let build_text = fs::read_to_string(folder.join("BUILD.txt"))
        .ok()
        .map(|s| s.chars().take(4096).collect::<String>())
        .unwrap_or_default();

    let mut exe_fallback: Option<DetectedRuntime> = None;
    for entry in candidates {
        let m = &entry.manifest;
        let marker_hit = m
            .detection
            .as_ref()
            .is_some_and(|d| d.markers_any.iter().any(|rel| folder.join(rel).exists()));
        let build_hit = m
            .detection
            .as_ref()
            .and_then(|d| d.build_text_regex.as_deref())
            .filter(|_| !build_text.is_empty())
            .and_then(|pat| Regex::new(pat).ok())
            .is_some_and(|re| re.is_match(&build_text));
        let exe_hit = m
            .launch
            .primary
            .declared_executables()
            .into_iter()
            .any(|rel| folder.join(rel).is_file())
            || m.launch
                .fallback
                .as_ref()
                .is_some_and(|f| f.declared_executables().into_iter().any(|rel| folder.join(rel).is_file()));

        let extract_version = || {
            m.detection
                .as_ref()
                .and_then(|d| d.version_regex.as_deref())
                .and_then(|pat| Regex::new(pat).ok())
                .and_then(|re| {
                    re.find(folder_name)
                        .or_else(|| re.find(&build_text))
                        .map(|mat| mat.as_str().to_owned())
                })
        };

        if marker_hit || build_hit {
            return Some(DetectedRuntime {
                runtime_id: m.id.clone(),
                detected_version: extract_version(),
            });
        }
        if exe_hit && exe_fallback.is_none() {
            exe_fallback = Some(DetectedRuntime {
                runtime_id: m.id.clone(),
                detected_version: extract_version(),
            });
        }
    }

    exe_fallback
}

pub fn make_installation_id(runtime_id: &str, root_path: &Path) -> String {
    let raw = format!("{}|{}", runtime_id, root_path.to_string_lossy().to_ascii_lowercase());
    let digest = crate::catalog::sha256_hex(raw.as_bytes());
    format!("{}-{}", runtime_id, &digest[..8])
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::{default_catalog_dir, load_catalog_from_dir};

    fn temp_dir(label: &str) -> PathBuf {
        let nanos = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let path = std::env::temp_dir().join(format!("beyound-larp-ws-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn settings_roundtrip_atomically() {
        let root = temp_dir("settings");
        let paths = WorkspacePaths::from_root(root.clone());
        let mut settings = LauncherSettings {
            game_dir: Some("A:/Game".to_owned()),
            active_installation_id: Some("vodka-12345678".to_owned()),
            installations: vec![LocalInstallation {
                id: "vodka-12345678".to_owned(),
                display_name: "VODKA v0.9.2".to_owned(),
                root_path: "C:/VODKA".to_owned(),
                runtime_id: "vodka".to_owned(),
                detected_version: Some("v0.9.2".to_owned()),
                managed: false,
                channel_id: None,
            }],
            ..Default::default()
        };
        settings
            .save_mode_by_runtime
            .insert("larpcity-neo".to_owned(), SaveMode::Isolated);
        settings.save(&paths).expect("save settings");

        let loaded = LauncherSettings::load(&paths).expect("load settings");
        assert_eq!(loaded.game_dir.as_deref(), Some("A:/Game"));
        assert_eq!(loaded.save_mode_for("larpcity-neo"), SaveMode::Isolated);
        assert_eq!(loaded.save_mode_for("vodka"), SaveMode::Vault);
        assert_eq!(loaded.installations.len(), 1);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn detects_vodka_bogdy_and_larpcity_from_folder_signatures() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).expect("load catalog");

        let vodka_dir = temp_dir("vodka-v0.9.2");
        fs::write(vodka_dir.join("vodka-launcher.exe"), b"").expect("touch vodka-launcher");
        let d_vodka = detect_runtime_in_folder(&vodka_dir, &catalog).expect("detect vodka");
        assert_eq!(d_vodka.runtime_id, "vodka");
        assert_eq!(d_vodka.detected_version.as_deref(), Some("v0.9.2"));

        let bogdy_dir = temp_dir("victory-bogdy-v1.2.3");
        fs::create_dir_all(bogdy_dir.join("scripts")).expect("mkdir scripts");
        fs::write(bogdy_dir.join("scripts").join("PLAY_AMD.ps1"), b"").expect("touch script");
        let d_bogdy = detect_runtime_in_folder(&bogdy_dir, &catalog).expect("detect bogdy");
        assert_eq!(d_bogdy.runtime_id, "victory-bogdy");

        let lc_dir = temp_dir("larpcity-v4.6.0");
        fs::create_dir_all(lc_dir.join("bin")).expect("mkdir bin");
        fs::write(lc_dir.join("bin").join("larp.exe"), b"").expect("touch larp");
        fs::write(lc_dir.join("FRAME-GENERATION.md"), b"").expect("touch marker");
        let d_lc = detect_runtime_in_folder(&lc_dir, &catalog).expect("detect larpcity");
        assert_eq!(d_lc.runtime_id, "larpcity");

        let _ = fs::remove_dir_all(&vodka_dir);
        let _ = fs::remove_dir_all(&bogdy_dir);
        let _ = fs::remove_dir_all(&lc_dir);
    }
}
