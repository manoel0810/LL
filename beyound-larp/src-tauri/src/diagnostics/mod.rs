use std::fs::{self, File};
use std::io::{Read, Seek, SeekFrom, Write};
use std::path::Path;
use std::time::{SystemTime, UNIX_EPOCH};

use anyhow::{Context, Result};
use regex::Regex;
use serde::Serialize;
use zip::write::SimpleFileOptions;
use zip::{CompressionMethod, ZipWriter};

use crate::catalog::LoadedRuntimeV2;
use crate::preflight::SystemHealthReport;
use crate::workspace::{LauncherSettings, WorkspacePaths};

const MAX_LOG_TAIL_BYTES: u64 = 512 * 1024;

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
struct BundleSummary {
    app: &'static str,
    version: &'static str,
    os: &'static str,
    generated_unix: u64,
    active_installation_id: Option<String>,
    installation_count: usize,
    catalog_count: usize,
    active_save_profile: String,
}

fn replace_case_insensitive(haystack: &str, needle: &str, replacement: &str) -> String {
    if needle.is_empty() {
        return haystack.to_owned();
    }
    let pattern = format!("(?i){}", regex::escape(needle));
    match Regex::new(&pattern) {
        Ok(re) => re.replace_all(haystack, replacement).into_owned(),
        Err(_) => haystack.replace(needle, replacement),
    }
}

pub fn sanitize_text(input: &str, username: Option<&str>, home_dir: Option<&str>) -> String {
    let mut out = input.to_owned();

    if let Some(home) = home_dir.map(str::trim).filter(|s| s.len() >= 3) {
        out = replace_case_insensitive(&out, home, "<HOME>");
        let fwd = home.replace('\\', "/");
        if fwd != home {
            out = replace_case_insensitive(&out, &fwd, "<HOME>");
        }
    }

    if let Ok(email_re) = Regex::new(r"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}") {
        out = email_re.replace_all(&out, "<EMAIL>").into_owned();
    }

    if let Some(user) = username.map(str::trim).filter(|s| s.len() >= 3) {
        out = replace_case_insensitive(&out, user, "<USER>");
    }

    out
}

fn current_username() -> Option<String> {
    std::env::var("USERNAME")
        .or_else(|_| std::env::var("USER"))
        .ok()
        .filter(|s| !s.trim().is_empty())
}

fn current_home_dir() -> Option<String> {
    std::env::var("USERPROFILE")
        .or_else(|_| std::env::var("HOME"))
        .ok()
        .filter(|s| !s.trim().is_empty())
}

fn read_tail_utf8(path: &Path, max_bytes: u64) -> Result<String> {
    let mut file = File::open(path).with_context(|| format!("opening log {}", path.display()))?;
    let len = file.metadata()?.len();
    let start = len.saturating_sub(max_bytes);
    if start > 0 {
        file.seek(SeekFrom::Start(start))?;
    }
    let mut buf = Vec::new();
    file.read_to_end(&mut buf)?;
    Ok(String::from_utf8_lossy(&buf).into_owned())
}

pub fn create_sanitized_bundle(
    paths: &WorkspacePaths,
    settings: &LauncherSettings,
    catalog: &[LoadedRuntimeV2],
    health: &SystemHealthReport,
    output_zip: &Path,
) -> Result<String> {
    if let Some(parent) = output_zip.parent() {
        fs::create_dir_all(parent)
            .with_context(|| format!("creating bundle parent dir {}", parent.display()))?;
    }

    let tmp_path = output_zip.with_extension("zip.tmp");
    let username = current_username();
    let home_dir = current_home_dir();
    let options = SimpleFileOptions::default().compression_method(CompressionMethod::Deflated);

    {
        let file = File::create(&tmp_path)
            .with_context(|| format!("creating temp diagnostic zip {}", tmp_path.display()))?;
        let mut zip = ZipWriter::new(file);

        let generated_unix = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map(|d| d.as_secs())
            .unwrap_or(0);
        let summary = BundleSummary {
            app: "Beyound Larp",
            version: env!("CARGO_PKG_VERSION"),
            os: std::env::consts::OS,
            generated_unix,
            active_installation_id: settings.active_installation_id.clone(),
            installation_count: settings.installations.len(),
            catalog_count: catalog.len(),
            active_save_profile: settings.active_save_profile.clone(),
        };
        let summary_json = serde_json::to_string_pretty(&summary)?;
        zip.start_file("summary.json", options)?;
        zip.write_all(summary_json.as_bytes())?;

        let health_json = serde_json::to_string_pretty(health)?;
        let sanitized_health = sanitize_text(&health_json, username.as_deref(), home_dir.as_deref());
        zip.start_file("health.json", options)?;
        zip.write_all(sanitized_health.as_bytes())?;

        let envs_dir = paths.environments_dir();
        if envs_dir.is_dir()
            && let Ok(entries) = fs::read_dir(envs_dir)
        {
            for entry in entries.filter_map(Result::ok) {
                let env_path = entry.path();
                if !env_path.is_dir() {
                    continue;
                }
                let runtime_id = entry.file_name().to_string_lossy().to_string();
                let play_log = env_path.join("logs").join("play.log");
                if play_log.is_file()
                    && let Ok(tail) = read_tail_utf8(&play_log, MAX_LOG_TAIL_BYTES)
                {
                    let sanitized = sanitize_text(&tail, username.as_deref(), home_dir.as_deref());
                    let entry_name = format!("logs/{runtime_id}-play.log");
                    zip.start_file(entry_name, options)?;
                    zip.write_all(sanitized.as_bytes())?;
                }
            }
        }

        zip.finish().context("finalizing diagnostic zip")?;
    }

    fs::rename(&tmp_path, output_zip).with_context(|| {
        format!(
            "moving diagnostic zip {} -> {}",
            tmp_path.display(),
            output_zip.display()
        )
    })?;

    Ok(output_zip.to_string_lossy().to_string())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::preflight::{HardwareFacts, SystemHealthReport};

    #[test]
    fn sanitizes_pii_and_creates_zip_bundle() {
        let raw = r"Log for C:\Users\AliceSmith\AppData\Local\BeyoundLarp user=alicesmith mail=alice.smith@example.com";
        let clean = sanitize_text(raw, Some("AliceSmith"), Some(r"C:\Users\AliceSmith"));
        assert!(!clean.to_ascii_lowercase().contains("alicesmith"));
        assert!(!clean.contains("alice.smith@example.com"));
        assert!(clean.contains("<HOME>"));
        assert!(clean.contains("<EMAIL>"));

        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let root = std::env::temp_dir().join(format!("beyound-larp-diag-{nanos}"));
        let paths = WorkspacePaths::from_root(root.join("ws"));
        let log_dir = paths.environment_dir("vodka").join("logs");
        fs::create_dir_all(&log_dir).expect("mkdir logs");
        fs::write(log_dir.join("play.log"), b"started contact=dev@example.com\n").expect("write log");

        let health = SystemHealthReport {
            facts: HardwareFacts {
                os: "windows".to_owned(),
                gpu_name: "RTX 4070".to_owned(),
                gpu_vendor: "nvidia".to_owned(),
                vram_gb: 12.0,
                nvidia_driver: Some("572.16".to_owned()),
                driver_version: Some("572.16".to_owned()),
                has_multiple_gpus: false,
                gpu_high_perf_set: Some(true),
                ram_gb: 32.0,
                free_disk_gb: 200.0,
                hags_enabled: Some(true),
            },
            checks: Vec::new(),
            issue_count: 0,
        };

        let out_zip = root.join("diag.zip");
        let saved = create_sanitized_bundle(
            &paths,
            &LauncherSettings::default(),
            &[],
            &health,
            &out_zip,
        )
        .expect("create bundle");
        assert!(Path::new(&saved).is_file());

        let file = File::open(&out_zip).expect("open zip");
        let mut archive = zip::ZipArchive::new(file).expect("read zip");
        assert!(archive.by_name("summary.json").is_ok());
        assert!(archive.by_name("health.json").is_ok());
        let mut log_content = String::new();
        archive
            .by_name("logs/vodka-play.log")
            .expect("vodka log")
            .read_to_string(&mut log_content)
            .expect("read log");
        assert!(!log_content.contains("dev@example.com"));
        assert!(log_content.contains("<EMAIL>"));

        let _ = fs::remove_dir_all(&root);
    }
}
