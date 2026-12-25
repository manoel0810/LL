use std::collections::BTreeMap;

use anyhow::{Context, Result, ensure};
use serde::Deserialize;

use super::{
    AssetSpecV2, ChangelogSpecV2, ChannelAssetsV2, ConfigOptionV2, ConfigSpecV2,
    DependenciesSpecV2, DetectionSpecV2, IsolationConfigV2, LaunchConfigV2, LaunchStrategyV2,
    OptionTargetV2, PostInstallSpecV2, RuntimeChannelV2, RuntimeManifestV2, RuntimeSourceV2,
    RuntimeStatusV2, ShaderImpactRulesV2,
};

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct RuntimeManifestV1 {
    schema_version: u32,
    id: String,
    #[serde(default)]
    down: bool,
    display_name: String,
    badge_short: String,
    #[serde(default)]
    experimental: bool,
    source: SourceV1,
    channels: Vec<ChannelV1>,
    package_layout: PackageLayoutV1,
    #[serde(default)]
    detection_signatures: Option<DetectionV1>,
    #[serde(default)]
    changelog_rules: Option<ChangelogRulesV1>,
    #[serde(default)]
    extra_options: Vec<ExtraOptionV1>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct SourceV1 {
    kind: String,
    #[serde(default)]
    base_url: Option<String>,
    owner: String,
    repository: String,
    #[serde(default)]
    homepage_url: Option<String>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ChannelV1 {
    id: String,
    label_key: String,
    os: Vec<String>,
    gpu_vendors: Vec<String>,
    full_asset_pattern: String,
    #[serde(default)]
    update_asset_pattern: Option<String>,
    #[serde(default)]
    checksum_asset_names: Vec<String>,
    #[serde(default)]
    tag_include_regex: Option<String>,
    #[serde(default)]
    tag_exclude_regex: Option<String>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct PackageLayoutV1 {
    executable_relative_paths: Vec<String>,
    #[serde(default)]
    user_override_file: Option<String>,
    #[serde(default)]
    setup: Option<SetupV1>,
    #[serde(default)]
    launch: Option<LaunchScriptV1>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct SetupV1 {
    script: String,
    #[serde(default)]
    arguments: Vec<String>,
    #[serde(default)]
    completed_when_files_exist: Vec<String>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct LaunchScriptV1 {
    script: String,
    #[serde(default)]
    arguments: Vec<String>,
    #[serde(default = "default_pwsh")]
    shell: String,
}

fn default_pwsh() -> String {
    "pwsh".to_owned()
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct DetectionV1 {
    #[serde(default)]
    priority: Option<u32>,
    #[serde(default)]
    marker_files_any: Vec<String>,
    #[serde(default)]
    build_text_regex: Option<String>,
    #[serde(default)]
    tag_regex_from_folder: Option<String>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ChangelogRulesV1 {
    #[serde(default)]
    impact_scope_regex: Option<String>,
    #[serde(default)]
    impact_section_heading_regex: Option<String>,
    #[serde(default)]
    full_regex: Option<String>,
    #[serde(default)]
    partial_regex: Option<String>,
    #[serde(default)]
    none_regex: Option<String>,
    #[serde(default)]
    wave_lanes_reset_regex: Option<String>,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct ExtraOptionV1 {
    key: String,
    #[serde(rename = "type")]
    option_type: String,
    section: String,
    #[serde(default)]
    default: Option<serde_json::Value>,
    label_key: String,
    #[serde(default)]
    allowed_values: Vec<String>,
    #[serde(default)]
    gpu_vendors: Vec<String>,
    #[serde(default)]
    os: Vec<String>,
}

pub fn convert_v1_to_v2(bytes: &[u8]) -> Result<RuntimeManifestV2> {
    let v1: RuntimeManifestV1 =
        serde_json::from_slice(bytes).context("parsing legacy v1 runtime manifest")?;
    ensure!(
        v1.schema_version == 1,
        "expected v1 schemaVersion 1, got {}",
        v1.schema_version
    );
    ensure!(!v1.channels.is_empty(), "v1 manifest '{}' has no channels", v1.id);

    let status = if v1.down {
        RuntimeStatusV2::Down
    } else if v1.experimental {
        RuntimeStatusV2::Experimental
    } else {
        RuntimeStatusV2::Active
    };

    let channels = v1
        .channels
        .into_iter()
        .map(|ch| {
            let full_format = if ch.full_asset_pattern.contains("\\.001") {
                "split-zip"
            } else if ch.full_asset_pattern.to_ascii_lowercase().ends_with(".exe$") {
                "single-exe"
            } else {
                "zip"
            };
            let update = ch.update_asset_pattern.map(|pattern| AssetSpecV2 {
                pattern,
                format: "zip".to_owned(),
                preserve_paths: vec!["user.env".to_owned(), "data/**".to_owned()],
            });
            RuntimeChannelV2 {
                id: ch.id,
                label_key: ch.label_key,
                os: ch.os.into_iter().map(|s| s.to_ascii_lowercase()).collect(),
                gpu: ch
                    .gpu_vendors
                    .into_iter()
                    .map(|s| s.to_ascii_lowercase())
                    .collect(),
                tag_include_regex: ch.tag_include_regex,
                tag_exclude_regex: ch.tag_exclude_regex,
                assets: ChannelAssetsV2 {
                    full: AssetSpecV2 {
                        pattern: ch.full_asset_pattern,
                        format: full_format.to_owned(),
                        preserve_paths: Vec::new(),
                    },
                    update,
                    checksums: ch.checksum_asset_names,
                },
            }
        })
        .collect();

    let dependencies = v1.package_layout.setup.map(|setup| DependenciesSpecV2 {
        required: Vec::new(),
        optional_by_gpu: BTreeMap::new(),
        post_install: Some(PostInstallSpecV2 {
            executable: setup.script,
            args: setup.arguments,
            completed_when_files_exist: setup.completed_when_files_exist,
        }),
    });

    let primary = if let Some(script) = v1.package_layout.launch {
        LaunchStrategyV2::Script {
            script: script.script,
            shell: script.shell.to_ascii_lowercase(),
            working_dir: "{installDir}".to_owned(),
            args: script.arguments,
        }
    } else {
        let mut env = BTreeMap::new();
        env.insert("LARP_DATA_DIR".to_owned(), "{dataDir}".to_owned());
        env.insert("LARP_CACHE_DIR".to_owned(), "{cacheDir}".to_owned());
        LaunchStrategyV2::DirectCli {
            executable: None,
            executable_candidates: v1.package_layout.executable_relative_paths,
            working_dir: "{installDir}".to_owned(),
            args: vec!["run".to_owned(), "{gameExe}".to_owned(), "--execute".to_owned()],
            clear_env_prefixes: vec!["LARP_".to_owned()],
            user_env_file: v1.package_layout.user_override_file,
            env,
        }
    };

    let options = v1
        .extra_options
        .into_iter()
        .map(|opt| {
            let opt_id = opt.key.to_ascii_lowercase();
            let target = if opt.option_type.eq_ignore_ascii_case("bool") {
                OptionTargetV2::Env {
                    key: opt.key,
                    true_value: Some("1".to_owned()),
                    false_value: Some("0".to_owned()),
                }
            } else {
                OptionTargetV2::Env {
                    key: opt.key,
                    true_value: None,
                    false_value: None,
                }
            };
            ConfigOptionV2 {
                id: opt_id,
                section: opt.section.to_ascii_lowercase(),
                option_type: opt.option_type.to_ascii_lowercase(),
                choices: opt.allowed_values,
                min: None,
                max: None,
                optional: None,
                default: opt.default,
                label_key: opt.label_key,
                gpu: opt
                    .gpu_vendors
                    .into_iter()
                    .map(|s| s.to_ascii_lowercase())
                    .collect(),
                os: opt.os.into_iter().map(|s| s.to_ascii_lowercase()).collect(),
                depends_on: None,
                target,
            }
        })
        .collect();

    Ok(RuntimeManifestV2 {
        schema_version: 2,
        id: v1.id,
        name: v1.display_name,
        short_name: v1.badge_short,
        status,
        status_notice: None,
        source: RuntimeSourceV2 {
            provider: v1.source.kind.to_ascii_lowercase(),
            base_url: v1.source.base_url,
            owner: v1.source.owner,
            repo: v1.source.repository,
            homepage: v1.source.homepage_url,
        },
        channels,
        detection: v1.detection_signatures.map(|d| DetectionSpecV2 {
            priority: d.priority,
            markers_any: d.marker_files_any,
            build_text_regex: d.build_text_regex,
            version_regex: d.tag_regex_from_folder,
        }),
        isolation: IsolationConfigV2 {
            mode: "dedicated-env".to_owned(),
            save_vault_mode: "junction-default".to_owned(),
            title_id: "7952987A".to_owned(),
        },
        dependencies,
        launch: LaunchConfigV2 {
            primary,
            fallback: None,
        },
        shader_prep: None,
        config: ConfigSpecV2 {
            managed_by_native_launcher: false,
            external_schema_file: None,
            options,
        },
        changelog: v1.changelog_rules.map(|r| ChangelogSpecV2 {
            shader_impact: Some(ShaderImpactRulesV2 {
                scope_regex: r.impact_scope_regex,
                section_heading_regex: r.impact_section_heading_regex,
                full_regex: r.full_regex,
                partial_regex: r.partial_regex,
                none_regex: r.none_regex,
                wave_lanes_reset_regex: r.wave_lanes_reset_regex,
            }),
        }),
    })
}

#[cfg(test)]
mod tests {
    use std::fs;
    use std::path::Path;

    use super::*;

    fn legacy_catalog_dir() -> std::path::PathBuf {
        Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("..")
            .join("..")
            .join("runtimes-catalog")
    }

    #[test]
    fn converts_legacy_larp_amd_v1_to_v2() {
        let bytes = fs::read(legacy_catalog_dir().join("larp-amd.json")).expect("read v1 larp-amd");
        let v2 = convert_v1_to_v2(&bytes).expect("convert v1");
        assert_eq!(v2.schema_version, 2);
        assert_eq!(v2.id, "larp-amd");
        assert_eq!(v2.status, RuntimeStatusV2::Down);
        assert_eq!(v2.launch.primary.mode_name(), "direct-cli");
    }

    #[test]
    fn converts_legacy_victory_bogdy_v1_script_and_split_zip() {
        let bytes = fs::read(legacy_catalog_dir().join("victory-bogdy.json"))
            .expect("read v1 victory-bogdy");
        let v2 = convert_v1_to_v2(&bytes).expect("convert v1");
        assert_eq!(v2.status, RuntimeStatusV2::Experimental);
        assert_eq!(v2.launch.primary.mode_name(), "script");
        assert_eq!(v2.channels[0].assets.full.format, "split-zip");
    }

    #[test]
    fn converts_legacy_minixs_v1_single_exe_and_post_install() {
        let bytes = fs::read(legacy_catalog_dir().join("minixs.json")).expect("read v1 minixs");
        let v2 = convert_v1_to_v2(&bytes).expect("convert v1");
        assert_eq!(v2.channels[0].assets.full.format, "single-exe");
        let post = v2
            .dependencies
            .and_then(|d| d.post_install)
            .expect("post_install mapped");
        assert_eq!(post.executable, "MiniXS.exe");
        assert_eq!(post.args, vec!["get-d3d12"]);
    }
}
