pub mod sync;
pub mod v1_adapter;

use std::collections::BTreeMap;
use std::fs;
use std::path::Path;

use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};

#[derive(Debug, Clone, Copy, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum CatalogOrigin {
    Bundled,
    Remote,
    User,
    UserLegacyV1,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct CatalogIssue {
    pub file: String,
    pub message: String,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct MergedCatalog {
    pub runtimes: Vec<LoadedRuntimeV2>,
    pub issues: Vec<CatalogIssue>,
}

#[derive(Debug, Clone, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CatalogIndexV2 {
    pub schema_version: u32,
    pub generated_at: String,
    pub runtimes: Vec<CatalogIndexEntryV2>,
}

#[derive(Debug, Clone, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CatalogIndexEntryV2 {
    pub id: String,
    pub file: String,
    pub status: RuntimeStatusV2,
    pub sha256: String,
}

#[derive(Debug, Clone, Copy, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum RuntimeStatusV2 {
    Active,
    Down,
    Deprecated,
    Experimental,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeManifestV2 {
    pub schema_version: u32,
    pub id: String,
    pub name: String,
    pub short_name: String,
    pub status: RuntimeStatusV2,
    #[serde(default)]
    pub status_notice: Option<String>,
    pub source: RuntimeSourceV2,
    pub channels: Vec<RuntimeChannelV2>,
    #[serde(default)]
    pub detection: Option<DetectionSpecV2>,
    pub isolation: IsolationConfigV2,
    #[serde(default)]
    pub dependencies: Option<DependenciesSpecV2>,
    pub launch: LaunchConfigV2,
    #[serde(default)]
    pub shader_prep: Option<ShaderPrepSpecV2>,
    pub config: ConfigSpecV2,
    #[serde(default)]
    pub changelog: Option<ChangelogSpecV2>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeSourceV2 {
    pub provider: String,
    #[serde(default)]
    pub base_url: Option<String>,
    pub owner: String,
    pub repo: String,
    #[serde(default)]
    pub homepage: Option<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeChannelV2 {
    pub id: String,
    pub label_key: String,
    pub os: Vec<String>,
    pub gpu: Vec<String>,
    #[serde(default)]
    pub tag_include_regex: Option<String>,
    #[serde(default)]
    pub tag_exclude_regex: Option<String>,
    pub assets: ChannelAssetsV2,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ChannelAssetsV2 {
    pub full: AssetSpecV2,
    #[serde(default)]
    pub update: Option<AssetSpecV2>,
    pub checksums: Vec<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AssetSpecV2 {
    pub pattern: String,
    pub format: String,
    #[serde(default)]
    pub preserve_paths: Vec<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DetectionSpecV2 {
    #[serde(default)]
    pub priority: Option<u32>,
    #[serde(default)]
    pub markers_any: Vec<String>,
    #[serde(default)]
    pub build_text_regex: Option<String>,
    #[serde(default)]
    pub version_regex: Option<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IsolationConfigV2 {
    pub mode: String,
    pub save_vault_mode: String,
    pub title_id: String,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DependenciesSpecV2 {
    #[serde(default)]
    pub required: Vec<String>,
    #[serde(default)]
    pub optional_by_gpu: BTreeMap<String, Vec<String>>,
    #[serde(default)]
    pub post_install: Option<PostInstallSpecV2>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct PostInstallSpecV2 {
    pub executable: String,
    pub args: Vec<String>,
    pub completed_when_files_exist: Vec<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LaunchConfigV2 {
    pub primary: LaunchStrategyV2,
    #[serde(default)]
    pub fallback: Option<LaunchStrategyV2>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(tag = "mode", rename_all = "kebab-case")]
pub enum LaunchStrategyV2 {
    DelegateLauncher {
        executable: String,
        #[serde(rename = "workingDir")]
        working_dir: String,
        #[serde(default)]
        handoff: Option<DelegateHandoffV2>,
    },
    DirectCli {
        #[serde(default)]
        executable: Option<String>,
        #[serde(default, rename = "executableCandidates")]
        executable_candidates: Vec<String>,
        #[serde(rename = "workingDir")]
        working_dir: String,
        args: Vec<String>,
        #[serde(default, rename = "clearEnvPrefixes")]
        clear_env_prefixes: Vec<String>,
        #[serde(default, rename = "userEnvFile")]
        user_env_file: Option<String>,
        #[serde(default)]
        env: BTreeMap<String, String>,
    },
    Script {
        script: String,
        shell: String,
        #[serde(rename = "workingDir")]
        working_dir: String,
        args: Vec<String>,
    },
}

impl LaunchStrategyV2 {
    pub fn mode_name(&self) -> &'static str {
        match self {
            Self::DelegateLauncher { .. } => "delegate-launcher",
            Self::DirectCli { .. } => "direct-cli",
            Self::Script { .. } => "script",
        }
    }

    pub fn declared_executables(&self) -> Vec<&str> {
        match self {
            Self::DelegateLauncher { executable, .. } => vec![executable.as_str()],
            Self::DirectCli {
                executable,
                executable_candidates,
                ..
            } => {
                let mut list = Vec::new();
                if let Some(exe) = executable.as_deref() {
                    list.push(exe);
                }
                for cand in executable_candidates {
                    list.push(cand.as_str());
                }
                list
            }
            Self::Script { script, .. } => vec![script.as_str()],
        }
    }
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DelegateHandoffV2 {
    #[serde(default)]
    pub mode: Option<String>,
    #[serde(default)]
    pub single_instance: Option<bool>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ShaderPrepSpecV2 {
    pub supported: bool,
    pub executable: String,
    pub args_by_mode: BTreeMap<String, Vec<String>>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ConfigSpecV2 {
    pub managed_by_native_launcher: bool,
    #[serde(default)]
    pub external_schema_file: Option<String>,
    #[serde(default)]
    pub options: Vec<ConfigOptionV2>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ConfigOptionV2 {
    pub id: String,
    pub section: String,
    #[serde(rename = "type")]
    pub option_type: String,
    #[serde(default)]
    pub choices: Vec<String>,
    #[serde(default)]
    pub min: Option<i64>,
    #[serde(default)]
    pub max: Option<i64>,
    #[serde(default)]
    pub optional: Option<bool>,
    #[serde(default)]
    pub default: Option<serde_json::Value>,
    pub label_key: String,
    #[serde(default)]
    pub gpu: Vec<String>,
    #[serde(default)]
    pub os: Vec<String>,
    #[serde(default)]
    pub depends_on: Option<OptionDependencyV2>,
    pub target: OptionTargetV2,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct OptionDependencyV2 {
    pub id: String,
    #[serde(default)]
    pub equals: Option<serde_json::Value>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(tag = "kind", rename_all = "kebab-case")]
pub enum OptionTargetV2 {
    Template,
    CliFlag {
        flag: String,
    },
    Env {
        key: String,
        #[serde(default, rename = "trueValue")]
        true_value: Option<String>,
        #[serde(default, rename = "falseValue")]
        false_value: Option<String>,
    },
    Ini {
        file: String,
        #[serde(default)]
        section: Option<String>,
        key: String,
    },
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ChangelogSpecV2 {
    #[serde(default)]
    pub shader_impact: Option<ShaderImpactRulesV2>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ShaderImpactRulesV2 {
    #[serde(default)]
    pub scope_regex: Option<String>,
    #[serde(default)]
    pub section_heading_regex: Option<String>,
    #[serde(default)]
    pub full_regex: Option<String>,
    #[serde(default)]
    pub partial_regex: Option<String>,
    #[serde(default)]
    pub none_regex: Option<String>,
    #[serde(default)]
    pub wave_lanes_reset_regex: Option<String>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LoadedRuntimeV2 {
    pub manifest: RuntimeManifestV2,
    pub sha256: String,
    pub origin: CatalogOrigin,
    pub legacy_v1: bool,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeSummaryV2 {
    pub id: String,
    pub name: String,
    pub short_name: String,
    pub status: RuntimeStatusV2,
    pub provider: String,
    pub homepage: Option<String>,
    pub channel_count: usize,
    pub channel_ids: Vec<String>,
    pub option_count: usize,
    pub isolation_mode: String,
    pub save_vault_mode: String,
    pub launch_mode: String,
    pub has_fallback_launch: bool,
    pub managed_by_native_launcher: bool,
    pub supports_shader_prep: bool,
    pub sha256: String,
    pub origin: CatalogOrigin,
    pub legacy_v1: bool,
}

impl From<&LoadedRuntimeV2> for RuntimeSummaryV2 {
    fn from(entry: &LoadedRuntimeV2) -> Self {
        let m = &entry.manifest;
        Self {
            id: m.id.clone(),
            name: m.name.clone(),
            short_name: m.short_name.clone(),
            status: m.status,
            provider: m.source.provider.clone(),
            homepage: m.source.homepage.clone(),
            channel_count: m.channels.len(),
            channel_ids: m.channels.iter().map(|c| c.id.clone()).collect(),
            option_count: m.config.options.len(),
            isolation_mode: m.isolation.mode.clone(),
            save_vault_mode: m.isolation.save_vault_mode.clone(),
            launch_mode: m.launch.primary.mode_name().to_owned(),
            has_fallback_launch: m.launch.fallback.is_some(),
            managed_by_native_launcher: m.config.managed_by_native_launcher,
            supports_shader_prep: m.shader_prep.as_ref().is_some_and(|s| s.supported),
            sha256: entry.sha256.clone(),
            origin: entry.origin,
            legacy_v1: entry.legacy_v1,
        }
    }
}

pub fn sha256_hex(bytes: &[u8]) -> String {
    let mut hasher = Sha256::new();
    hasher.update(bytes);
    let digest = hasher.finalize();
    let mut hex = String::with_capacity(digest.len() * 2);
    for byte in digest {
        use std::fmt::Write;
        let _ = write!(&mut hex, "{byte:02x}");
    }
    hex
}

pub fn load_catalog_from_dir(dir: &Path) -> Result<Vec<LoadedRuntimeV2>> {
    load_indexed_dir(dir, CatalogOrigin::Bundled)
}

fn load_indexed_dir(dir: &Path, origin: CatalogOrigin) -> Result<Vec<LoadedRuntimeV2>> {
    let index_path = dir.join("index.json");
    let index_bytes = fs::read(&index_path)
        .with_context(|| format!("reading catalog index {}", index_path.display()))?;
    let index: CatalogIndexV2 = serde_json::from_slice(&index_bytes)
        .with_context(|| format!("parsing catalog index {}", index_path.display()))?;
    ensure!(
        index.schema_version == 2,
        "unsupported catalog index schemaVersion {} (expected 2)",
        index.schema_version
    );

    let mut loaded = Vec::with_capacity(index.runtimes.len());
    for entry in &index.runtimes {
        ensure!(
            Path::new(&entry.file).components().count() == 1,
            "invalid manifest filename '{}'",
            entry.file
        );
        let manifest_path = dir.join(&entry.file);
        let bytes = fs::read(&manifest_path)
            .with_context(|| format!("reading manifest {}", manifest_path.display()))?;
        let actual_sha = sha256_hex(&bytes);
        ensure!(
            actual_sha.eq_ignore_ascii_case(&entry.sha256),
            "SHA-256 mismatch for {}: expected {}, got {}",
            entry.file,
            entry.sha256,
            actual_sha
        );
        let manifest: RuntimeManifestV2 = serde_json::from_slice(&bytes)
            .with_context(|| format!("parsing manifest {}", manifest_path.display()))?;
        ensure!(
            manifest.schema_version == 2,
            "manifest {} has schemaVersion {} (expected 2)",
            entry.file,
            manifest.schema_version
        );
        ensure!(
            manifest.id == entry.id,
            "manifest {} id '{}' does not match index id '{}'",
            entry.file,
            manifest.id,
            entry.id
        );
        ensure!(
            manifest.status == entry.status,
            "manifest {} status does not match index status",
            entry.file
        );
        loaded.push(LoadedRuntimeV2 {
            manifest,
            sha256: actual_sha,
            origin,
            legacy_v1: false,
        });
    }

    Ok(loaded)
}

pub fn load_merged_catalog(
    bundled_dir: &Path,
    remote_dir: &Path,
    user_dir: &Path,
) -> Result<MergedCatalog> {
    let mut map: BTreeMap<String, LoadedRuntimeV2> = BTreeMap::new();
    let mut issues: Vec<CatalogIssue> = Vec::new();

    for entry in load_indexed_dir(bundled_dir, CatalogOrigin::Bundled)? {
        map.insert(entry.manifest.id.clone(), entry);
    }

    if remote_dir.join("index.json").is_file() {
        match load_indexed_dir(remote_dir, CatalogOrigin::Remote) {
            Ok(remote_entries) => {
                for entry in remote_entries {
                    map.insert(entry.manifest.id.clone(), entry);
                }
            }
            Err(err) => issues.push(CatalogIssue {
                file: "remote/index.json".to_owned(),
                message: format!("{err:#}"),
            }),
        }
    }

    if user_dir.is_dir() {
        for item in fs::read_dir(user_dir)? {
            let item = item?;
            let path = item.path();
            if !path.is_file() || path.extension().and_then(|e| e.to_str()) != Some("json") {
                continue;
            }
            let file_name = item.file_name().to_string_lossy().to_string();
            if file_name == "index.json" {
                continue;
            }
            match parse_user_manifest(&path) {
                Ok(entry) => {
                    map.insert(entry.manifest.id.clone(), entry);
                }
                Err(err) => issues.push(CatalogIssue {
                    file: file_name,
                    message: format!("{err:#}"),
                }),
            }
        }
    }

    let mut runtimes: Vec<LoadedRuntimeV2> = map.into_values().collect();
    runtimes.sort_by(|a, b| {
        let rank = |s: RuntimeStatusV2| match s {
            RuntimeStatusV2::Active => 0,
            RuntimeStatusV2::Experimental => 1,
            RuntimeStatusV2::Deprecated => 2,
            RuntimeStatusV2::Down => 3,
        };
        rank(a.manifest.status)
            .cmp(&rank(b.manifest.status))
            .then_with(|| a.manifest.id.cmp(&b.manifest.id))
    });

    Ok(MergedCatalog { runtimes, issues })
}

fn parse_user_manifest(path: &Path) -> Result<LoadedRuntimeV2> {
    let bytes = fs::read(path).with_context(|| format!("reading {}", path.display()))?;
    let sha256 = sha256_hex(&bytes);
    let value: serde_json::Value =
        serde_json::from_slice(&bytes).with_context(|| format!("parsing {}", path.display()))?;
    let version = value
        .get("schemaVersion")
        .and_then(serde_json::Value::as_u64)
        .unwrap_or(0);

    match version {
        2 => {
            let manifest: RuntimeManifestV2 =
                serde_json::from_value(value).context("parsing user v2 manifest")?;
            Ok(LoadedRuntimeV2 {
                manifest,
                sha256,
                origin: CatalogOrigin::User,
                legacy_v1: false,
            })
        }
        1 => {
            let manifest = v1_adapter::convert_v1_to_v2(&bytes)?;
            Ok(LoadedRuntimeV2 {
                manifest,
                sha256,
                origin: CatalogOrigin::UserLegacyV1,
                legacy_v1: true,
            })
        }
        other => anyhow::bail!("unsupported schemaVersion {other} (expected 1 or 2)"),
    }
}

pub fn default_catalog_dir() -> std::path::PathBuf {
    if let Ok(exe) = std::env::current_exe()
        && let Some(exe_dir) = exe.parent()
    {
        let bundled = exe_dir.join("catalog").join("v2");
        if bundled.join("index.json").is_file() {
            return bundled;
        }
    }
    Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("..")
        .join("..")
        .join("catalog")
        .join("v2")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn loads_all_six_v2_catalog_manifests_with_valid_sha256() {
        let dir = default_catalog_dir();
        let loaded = load_catalog_from_dir(&dir).expect("catalog/v2 must load cleanly");
        assert!(loaded.len() >= 7);

        let vodka = loaded
            .iter()
            .find(|r| r.manifest.id == "vodka")
            .expect("vodka must exist");
        assert_eq!(vodka.manifest.launch.primary.mode_name(), "delegate-launcher");
        assert!(vodka.manifest.launch.fallback.is_some());
        assert!(vodka.manifest.config.managed_by_native_launcher);

        let vodka_c = loaded
            .iter()
            .find(|r| r.manifest.id == "vodka-continued")
            .expect("vodka-continued must exist");
        assert_eq!(vodka_c.manifest.launch.primary.mode_name(), "delegate-launcher");
        assert!(vodka_c
            .manifest
            .launch
            .primary
            .declared_executables()
            .contains(&"vodka-continued-launcher.exe"));
        assert!(vodka_c.manifest.launch.fallback.is_some());
        assert!(vodka_c.manifest.config.managed_by_native_launcher);
        assert!(RuntimeSummaryV2::from(vodka_c).supports_shader_prep);

        let bogdy = loaded
            .iter()
            .find(|r| r.manifest.id == "victory-bogdy")
            .expect("victory-bogdy must exist");
        assert_eq!(bogdy.manifest.launch.primary.mode_name(), "script");

        let larpcity = loaded
            .iter()
            .find(|r| r.manifest.id == "larpcity")
            .expect("larpcity must exist");
        assert_eq!(larpcity.manifest.channels.len(), 4);
        assert_eq!(larpcity.manifest.launch.primary.mode_name(), "direct-cli");
        assert!(larpcity.manifest.config.options.len() >= 5);
    }

    #[test]
    fn rejects_manifest_with_tampered_sha256() {
        let stamp = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let tmp = std::env::temp_dir().join(format!("beyound-larp-cat-test-{stamp}"));
        fs::create_dir_all(&tmp).expect("mkdir");
        fs::write(tmp.join("a.json"), b"{}").expect("write manifest");
        fs::write(
            tmp.join("index.json"),
            r#"{"schemaVersion":2,"generatedAt":"2026-12-24T00:00:00Z","runtimes":[{"id":"a","file":"a.json","status":"active","sha256":"0000"}]}"#,
        )
        .expect("write index");

        let err = load_catalog_from_dir(&tmp).expect_err("must reject wrong sha256");
        assert!(err.to_string().contains("SHA-256 mismatch"), "{err}");
        let _ = fs::remove_dir_all(&tmp);
    }
}
