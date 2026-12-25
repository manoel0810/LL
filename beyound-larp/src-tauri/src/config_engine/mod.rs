use std::collections::{BTreeMap, HashSet};
use std::fs;
use std::path::{Component, Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

use anyhow::{Context, Result, bail, ensure};
use serde::{Deserialize, Serialize};
use serde_json::Value;

use crate::catalog::{OptionTargetV2, RuntimeManifestV2};
use crate::saves::validate_profile_name;
use crate::workspace::WorkspacePaths;

#[derive(Debug, Clone, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct DynamicOptionItem {
    pub id: String,
    pub section: String,
    pub tab: String,
    #[serde(rename = "type")]
    pub option_type: String,
    pub label: String,
    pub label_is_key: bool,
    pub choices: Vec<String>,
    pub min: Option<i64>,
    pub max: Option<i64>,
    pub default_value: String,
    pub current_value: String,
    pub target_kind: String,
    pub source: String,
    pub depends_on_id: Option<String>,
    pub depends_on_equals: Option<String>,
    pub card_hint: Option<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct NamedOptionProfile {
    pub name: String,
    pub runtime_id: String,
    pub values: BTreeMap<String, String>,
    pub updated_unix: u64,
}

#[derive(Debug, Clone, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeOptionsSchemaDto {
    pub runtime_id: String,
    pub managed_by_native_launcher: bool,
    pub using_fallback: bool,
    pub has_external_schema: bool,
    pub options: Vec<DynamicOptionItem>,
    pub profiles: Vec<NamedOptionProfile>,
}

#[derive(Debug, Deserialize)]
struct ExternalSchemaFile {
    #[serde(default)]
    tabs: Vec<ExternalTab>,
}

#[derive(Debug, Deserialize)]
struct ExternalTab {
    #[serde(default)]
    label: Option<String>,
    #[serde(default)]
    title: Option<String>,
    #[serde(default)]
    sections: Vec<ExternalSection>,
}

#[derive(Debug, Deserialize)]
struct ExternalSection {
    #[serde(default)]
    label: Option<String>,
    #[serde(default)]
    title: Option<String>,
    #[serde(default)]
    rows: Vec<ExternalRow>,
}

#[derive(Debug, Deserialize)]
struct ExternalRow {
    k: String,
    #[serde(default)]
    src: Option<String>,
    #[serde(default)]
    l: Option<String>,
    #[serde(default)]
    a: Option<String>,
    #[serde(default)]
    c: Option<Vec<Value>>,
    #[serde(default)]
    dflt: Option<Value>,
    #[serde(default)]
    card: Option<String>,
    #[serde(default)]
    needs: Option<Value>,
}

fn value_to_string(v: &Value) -> String {
    match v {
        Value::Null => String::new(),
        Value::Bool(b) => b.to_string(),
        Value::Number(n) => n.to_string(),
        Value::String(s) => s.clone(),
        other => other.to_string(),
    }
}

fn matches_filter(list: &[String], current: &str) -> bool {
    if list.is_empty() {
        return true;
    }
    let cur = current.trim().to_ascii_lowercase();
    list.iter()
        .any(|item| item.eq_ignore_ascii_case("any") || item.eq_ignore_ascii_case(&cur))
}

fn resolve_safe_relative(root: &Path, rel: &str) -> Result<PathBuf> {
    let rel_path = Path::new(rel);
    ensure!(!rel.trim().is_empty(), "external schema path cannot be empty");
    ensure!(
        !rel_path.is_absolute(),
        "external schema path must be relative"
    );
    for comp in rel_path.components() {
        match comp {
            Component::Normal(_) => {}
            _ => bail!("external schema path '{}' contains invalid traversal", rel),
        }
    }
    Ok(root.join(rel_path))
}

fn parse_needs(needs: Option<&Value>) -> (Option<String>, Option<String>) {
    match needs {
        Some(Value::String(s)) => {
            let trimmed = s.trim();
            if trimmed.is_empty() {
                (None, None)
            } else if let Some((k, v)) = trimmed.split_once('=') {
                (Some(k.trim().to_owned()), Some(v.trim().to_owned()))
            } else {
                (Some(trimmed.to_owned()), Some("true".to_owned()))
            }
        }
        Some(Value::Object(map)) => {
            let id = map
                .get("id")
                .and_then(Value::as_str)
                .map(|s| s.trim().to_owned())
                .filter(|s| !s.is_empty());
            let eq = map.get("equals").map(value_to_string);
            (id, eq)
        }
        _ => (None, None),
    }
}

fn infer_external_type(row: &ExternalRow, default_val: &str, choices: &[String]) -> String {
    if !choices.is_empty() {
        return "enum".to_owned();
    }
    if matches!(row.dflt, Some(Value::Bool(_))) {
        return "bool".to_owned();
    }
    if matches!(row.dflt, Some(Value::Number(ref n)) if n.is_i64() || n.is_u64()) {
        return "int".to_owned();
    }
    if matches!(
        default_val.to_ascii_lowercase().as_str(),
        "true" | "false" | "on" | "off"
    ) {
        return "bool".to_owned();
    }
    if row
        .a
        .as_deref()
        .is_some_and(|a| a.eq_ignore_ascii_case("toggle") || a.eq_ignore_ascii_case("bool"))
    {
        return "bool".to_owned();
    }
    "string".to_owned()
}

pub fn build_runtime_options_schema(
    manifest: &RuntimeManifestV2,
    install_root: Option<&Path>,
    gpu_vendor: &str,
    host_os: &str,
    saved_values: &BTreeMap<String, String>,
    use_fallback: bool,
    named_profiles: Vec<NamedOptionProfile>,
) -> RuntimeOptionsSchemaDto {
    let mut options = Vec::new();
    let mut seen_ids = HashSet::new();

    for opt in &manifest.config.options {
        if !matches_filter(&opt.gpu, gpu_vendor) || !matches_filter(&opt.os, host_os) {
            continue;
        }
        if !seen_ids.insert(opt.id.clone()) {
            continue;
        }
        let default_value = opt.default.as_ref().map(value_to_string).unwrap_or_default();
        let current_value = saved_values
            .get(&opt.id)
            .cloned()
            .unwrap_or_else(|| default_value.clone());
        let target_kind = match &opt.target {
            OptionTargetV2::Template => "template",
            OptionTargetV2::CliFlag { .. } => "cli-flag",
            OptionTargetV2::Env { .. } => "env",
            OptionTargetV2::Ini { .. } => "ini",
        }
        .to_owned();

        let (depends_on_id, depends_on_equals) = match &opt.depends_on {
            Some(dep) => (
                Some(dep.id.clone()),
                dep.equals.as_ref().map(value_to_string),
            ),
            None => (None, None),
        };

        options.push(DynamicOptionItem {
            id: opt.id.clone(),
            section: opt.section.clone(),
            tab: "runtime".to_owned(),
            option_type: opt.option_type.clone(),
            label: opt.label_key.clone(),
            label_is_key: true,
            choices: opt.choices.clone(),
            min: opt.min,
            max: opt.max,
            default_value,
            current_value,
            target_kind,
            source: "manifest".to_owned(),
            depends_on_id,
            depends_on_equals,
            card_hint: None,
        });
    }

    let mut has_external_schema = false;
    if let Some(rel) = manifest.config.external_schema_file.as_deref()
        && let Some(root) = install_root
        && let Ok(schema_path) = resolve_safe_relative(root, rel)
        && schema_path.is_file()
        && let Ok(bytes) = fs::read(&schema_path)
        && let Ok(ext) = serde_json::from_slice::<ExternalSchemaFile>(&bytes)
    {
        has_external_schema = true;
        for (ti, tab) in ext.tabs.into_iter().enumerate() {
            let tab_label = tab
                .label
                .or(tab.title)
                .unwrap_or_else(|| format!("Tab {}", ti + 1));
            for (si, section) in tab.sections.into_iter().enumerate() {
                let section_label = section
                    .label
                    .or(section.title)
                    .unwrap_or_else(|| format!("Section {}", si + 1));
                for row in section.rows {
                    let id = row.k.trim().to_owned();
                    if id.is_empty() || !seen_ids.insert(id.clone()) {
                        continue;
                    }
                    let choices: Vec<String> = row
                        .c
                        .as_deref()
                        .unwrap_or(&[])
                        .iter()
                        .map(value_to_string)
                        .collect();
                    let default_value = row.dflt.as_ref().map(value_to_string).unwrap_or_default();
                    let option_type = infer_external_type(&row, &default_value, &choices);
                    let current_value = saved_values
                        .get(&id)
                        .cloned()
                        .unwrap_or_else(|| default_value.clone());
                    let (depends_on_id, depends_on_equals) = parse_needs(row.needs.as_ref());
                    let label = row
                        .l
                        .filter(|s| !s.trim().is_empty())
                        .unwrap_or_else(|| id.clone());
                    let target_kind = row
                        .src
                        .filter(|s| !s.trim().is_empty())
                        .unwrap_or_else(|| "external".to_owned());

                    options.push(DynamicOptionItem {
                        id,
                        section: section_label.clone(),
                        tab: tab_label.clone(),
                        option_type,
                        label,
                        label_is_key: false,
                        choices,
                        min: None,
                        max: None,
                        default_value,
                        current_value,
                        target_kind,
                        source: "external".to_owned(),
                        depends_on_id,
                        depends_on_equals,
                        card_hint: row.card,
                    });
                }
            }
        }
    }

    RuntimeOptionsSchemaDto {
        runtime_id: manifest.id.clone(),
        managed_by_native_launcher: manifest.config.managed_by_native_launcher,
        using_fallback: use_fallback,
        has_external_schema,
        options,
        profiles: named_profiles,
    }
}

pub fn recommend_vram_preset(vram_gb: f64, manifest: &RuntimeManifestV2) -> BTreeMap<String, String> {
    let mut preset = BTreeMap::new();
    let is_low_vram = vram_gb > 0.0 && vram_gb < 10.0;

    for opt in &manifest.config.options {
        let id_lower = opt.id.to_ascii_lowercase();
        if id_lower == "console"
            || (opt.choices.iter().any(|c| c == "series-s")
                && opt.choices.iter().any(|c| c == "series-x"))
        {
            let target = if is_low_vram { "series-s" } else { "series-x" };
            if opt.choices.is_empty() || opt.choices.iter().any(|c| c == target) {
                preset.insert(opt.id.clone(), target.to_owned());
            }
        } else if (id_lower.contains("card_budget") || id_lower.contains("vram_budget"))
            && vram_gb > 0.0
        {
            let min = opt.min.unwrap_or(1);
            let max = opt.max.unwrap_or(64_000);
            let raw = if max > 256 {
                (vram_gb * 1024.0 * 0.65).round() as i64
            } else {
                (vram_gb * 0.65).round() as i64
            };
            preset.insert(opt.id.clone(), raw.clamp(min, max).to_string());
        }
    }

    preset
}

fn now_unix() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

fn profile_file_path(paths: &WorkspacePaths, runtime_id: &str, name: &str) -> Result<PathBuf> {
    let valid_runtime = validate_profile_name(runtime_id)?;
    let valid_name = validate_profile_name(name)?;
    Ok(paths
        .option_profiles_dir(&valid_runtime)
        .join(format!("{valid_name}.json")))
}

pub fn list_named_profiles(paths: &WorkspacePaths, runtime_id: &str) -> Vec<NamedOptionProfile> {
    let Ok(valid_runtime) = validate_profile_name(runtime_id) else {
        return Vec::new();
    };
    let dir = paths.option_profiles_dir(&valid_runtime);
    let Ok(entries) = fs::read_dir(dir) else {
        return Vec::new();
    };
    let mut profiles = Vec::new();
    for entry in entries.filter_map(Result::ok) {
        let path = entry.path();
        if path.extension().and_then(|e| e.to_str()) != Some("json") {
            continue;
        }
        if let Ok(bytes) = fs::read(&path)
            && let Ok(profile) = serde_json::from_slice::<NamedOptionProfile>(&bytes)
        {
            profiles.push(profile);
        }
    }
    profiles.sort_by(|a, b| a.name.cmp(&b.name));
    profiles
}

pub fn save_named_profile(
    paths: &WorkspacePaths,
    runtime_id: &str,
    name: &str,
    values: &BTreeMap<String, String>,
) -> Result<NamedOptionProfile> {
    let valid_name = validate_profile_name(name)?;
    let path = profile_file_path(paths, runtime_id, &valid_name)?;
    if let Some(parent) = path.parent() {
        fs::create_dir_all(parent)
            .with_context(|| format!("creating profiles dir {}", parent.display()))?;
    }
    let profile = NamedOptionProfile {
        name: valid_name,
        runtime_id: runtime_id.to_owned(),
        values: values.clone(),
        updated_unix: now_unix(),
    };
    let tmp = path.with_extension("json.tmp");
    let bytes = serde_json::to_vec_pretty(&profile).context("serializing option profile")?;
    fs::write(&tmp, bytes).with_context(|| format!("writing {}", tmp.display()))?;
    fs::rename(&tmp, &path).with_context(|| format!("replacing {}", path.display()))?;
    Ok(profile)
}

pub fn load_named_profile(
    paths: &WorkspacePaths,
    runtime_id: &str,
    name: &str,
) -> Result<NamedOptionProfile> {
    let path = profile_file_path(paths, runtime_id, name)?;
    let bytes = fs::read(&path).with_context(|| format!("reading profile {}", path.display()))?;
    serde_json::from_slice(&bytes).with_context(|| format!("parsing profile {}", path.display()))
}

pub fn delete_named_profile(paths: &WorkspacePaths, runtime_id: &str, name: &str) -> Result<()> {
    let path = profile_file_path(paths, runtime_id, name)?;
    if path.is_file() {
        fs::remove_file(&path).with_context(|| format!("deleting profile {}", path.display()))?;
    }
    Ok(())
}

pub fn export_named_profile_json(
    paths: &WorkspacePaths,
    runtime_id: &str,
    name: &str,
) -> Result<String> {
    let profile = load_named_profile(paths, runtime_id, name)?;
    serde_json::to_string_pretty(&profile).context("serializing exported profile")
}

pub fn import_named_profile_json(
    paths: &WorkspacePaths,
    runtime_id: &str,
    raw_json: &str,
) -> Result<NamedOptionProfile> {
    let parsed: NamedOptionProfile =
        serde_json::from_str(raw_json).context("parsing imported option profile JSON")?;
    save_named_profile(paths, runtime_id, &parsed.name, &parsed.values)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::{default_catalog_dir, load_merged_catalog};
    use crate::isolation::provision_environment_for_profile;
    use crate::launcher::plan_launch;
    use crate::workspace::{SaveMode, detect_runtime_in_folder};

    fn temp_dir(label: &str) -> PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let path = std::env::temp_dir().join(format!("beyound-larp-cfg-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn zero_code_new_runtime_works_end_to_end() {
        let root = temp_dir("zero-code");
        let remote = root.join("remote");
        let user_cat = root.join("catalog-user");
        let install_dir = root.join("aurora-xs-v1.0.0");
        let game_dir = root.join("game");
        fs::create_dir_all(&user_cat).expect("mkdir user_cat");
        fs::create_dir_all(&install_dir).expect("mkdir install");
        fs::create_dir_all(&game_dir).expect("mkdir game");
        fs::write(install_dir.join("aurora.exe"), b"").expect("touch aurora");
        fs::write(install_dir.join("aurora.marker"), b"").expect("touch marker");
        fs::write(game_dir.join("Title.exe"), b"").expect("touch Title.exe");

        let manifest_json = serde_json::json!({
            "schemaVersion": 2,
            "id": "aurora-xs",
            "name": "Aurora XS",
            "shortName": "Aurora",
            "status": "experimental",
            "source": {
                "provider": "github",
                "owner": "example",
                "repo": "aurora-xs"
            },
            "channels": [{
                "id": "windows-x64",
                "labelKey": "channel.windows_x64",
                "os": ["windows"],
                "gpu": ["nvidia", "amd"],
                "assets": {
                    "full": { "pattern": "^aurora\\.zip$", "format": "zip" },
                    "checksums": ["SHA256SUMS.txt"]
                }
            }],
            "detection": {
                "priority": 200,
                "markersAny": ["aurora.marker"],
                "versionRegex": "v\\d+\\.\\d+\\.\\d+"
            },
            "isolation": {
                "mode": "dedicated-env",
                "saveVaultMode": "junction-default",
                "titleId": "7952987A"
            },
            "launch": {
                "primary": {
                    "mode": "direct-cli",
                    "executable": "aurora.exe",
                    "workingDir": "{installDir}",
                    "args": ["run", "{gameExe}"]
                }
            },
            "config": {
                "managedByNativeLauncher": false,
                "options": [
                    {
                        "id": "console",
                        "section": "hardware",
                        "type": "enum",
                        "choices": ["series-s", "series-x"],
                        "default": "series-x",
                        "labelKey": "opt.console",
                        "target": { "kind": "cli-flag", "flag": "--console" }
                    },
                    {
                        "id": "fast_mode",
                        "section": "perf",
                        "type": "bool",
                        "default": false,
                        "labelKey": "opt.fast_mode",
                        "target": { "kind": "env", "key": "AURORA_FAST", "trueValue": "1", "falseValue": "0" }
                    }
                ]
            }
        });
        fs::write(
            user_cat.join("aurora-xs.json"),
            serde_json::to_vec_pretty(&manifest_json).expect("serialize"),
        )
        .expect("write manifest");

        let merged = load_merged_catalog(&default_catalog_dir(), &remote, &user_cat)
            .expect("load merged catalog");
        let aurora = merged
            .runtimes
            .iter()
            .find(|r| r.manifest.id == "aurora-xs")
            .expect("aurora-xs loaded dynamically");

        let detected = detect_runtime_in_folder(&install_dir, &merged.runtimes)
            .expect("aurora-xs detected");
        assert_eq!(detected.runtime_id, "aurora-xs");
        assert_eq!(detected.detected_version.as_deref(), Some("v1.0.0"));

        let paths = WorkspacePaths::from_root(root.join("ws"));
        let env_dirs =
            provision_environment_for_profile(&paths, &aurora.manifest, SaveMode::Vault, "default")
                .expect("provision env");

        let mut preset = recommend_vram_preset(8.0, &aurora.manifest);
        assert_eq!(preset.get("console").map(String::as_str), Some("series-s"));
        preset.insert("fast_mode".to_owned(), "true".to_owned());

        let schema = build_runtime_options_schema(
            &aurora.manifest,
            Some(&install_dir),
            "nvidia",
            "windows",
            &preset,
            false,
            Vec::new(),
        );
        assert_eq!(schema.options.len(), 2);
        assert_eq!(schema.options[0].current_value, "series-s");

        let plan = plan_launch(&aurora.manifest, &install_dir, &env_dirs, &game_dir, false, &preset)
            .expect("plan launch");
        assert!(plan.args.windows(2).any(|w| w == ["--console", "series-s"]));
        assert_eq!(plan.env.get("AURORA_FAST").map(String::as_str), Some("1"));

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn loads_external_launcher_options_json_and_named_profiles() {
        let root = temp_dir("ext-profiles");
        let paths = WorkspacePaths::from_root(root.join("ws"));
        let install_dir = root.join("install");
        fs::create_dir_all(&install_dir).expect("mkdir install");

        let ext = serde_json::json!({
            "tabs": [{
                "label": "Graphics",
                "sections": [{
                    "label": "Budget",
                    "rows": [
                        {
                            "k": "card_budget_mb",
                            "src": "ini",
                            "l": "Card Budget (MB)",
                            "c": ["4096", "8192"],
                            "dflt": "8192",
                            "card": "vram"
                        },
                        {
                            "k": "async_shaders",
                            "src": "env",
                            "l": "Async Shaders",
                            "a": "toggle",
                            "dflt": true,
                            "needs": "card_budget_mb=8192"
                        },
                        {
                            "k": "../bad",
                            "l": "Duplicate check",
                            "dflt": "x"
                        }
                    ]
                }]
            }]
        });
        fs::write(
            install_dir.join("launcher-options.json"),
            serde_json::to_vec(&ext).expect("serialize"),
        )
        .expect("write external schema");

        let manifest: RuntimeManifestV2 = serde_json::from_value(serde_json::json!({
            "schemaVersion": 2,
            "id": "demo-ext",
            "name": "Demo Ext",
            "shortName": "Demo",
            "status": "experimental",
            "source": { "provider": "github", "owner": "a", "repo": "b" },
            "channels": [{
                "id": "win",
                "labelKey": "channel.windows_x64",
                "os": ["windows"],
                "gpu": ["nvidia"],
                "assets": { "full": { "pattern": "^d\\.zip$", "format": "zip" }, "checksums": ["SHA256SUMS.txt"] }
            }],
            "isolation": { "mode": "dedicated-env", "saveVaultMode": "junction-default", "titleId": "7952987A" },
            "launch": { "primary": { "mode": "direct-cli", "executable": "d.exe", "workingDir": "{installDir}", "args": [] } },
            "config": {
                "managedByNativeLauncher": false,
                "externalSchemaFile": "launcher-options.json",
                "options": []
            }
        }))
        .expect("parse manifest");

        let mut vals = BTreeMap::new();
        vals.insert("card_budget_mb".to_owned(), "4096".to_owned());
        save_named_profile(&paths, "demo-ext", "low-vram", &vals).expect("save profile");
        let exported = export_named_profile_json(&paths, "demo-ext", "low-vram").expect("export");
        delete_named_profile(&paths, "demo-ext", "low-vram").expect("delete");
        assert!(list_named_profiles(&paths, "demo-ext").is_empty());

        let imported =
            import_named_profile_json(&paths, "demo-ext", &exported).expect("import profile");
        assert_eq!(imported.name, "low-vram");
        let profiles = list_named_profiles(&paths, "demo-ext");
        assert_eq!(profiles.len(), 1);

        let schema = build_runtime_options_schema(
            &manifest,
            Some(&install_dir),
            "nvidia",
            "windows",
            &vals,
            false,
            profiles,
        );
        assert!(schema.has_external_schema);
        assert_eq!(schema.options.len(), 3);
        assert_eq!(schema.options[0].option_type, "enum");
        assert_eq!(schema.options[0].current_value, "4096");
        assert_eq!(schema.options[1].option_type, "bool");
        assert_eq!(schema.options[1].depends_on_id.as_deref(), Some("card_budget_mb"));
        assert_eq!(schema.options[1].depends_on_equals.as_deref(), Some("8192"));

        let _ = fs::remove_dir_all(&root);
    }
}
