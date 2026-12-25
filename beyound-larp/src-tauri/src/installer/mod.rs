use std::collections::BTreeMap;
use std::fs::{self, File, OpenOptions};
use std::io::{Read, Write};
use std::path::{Component, Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

use anyhow::{Context, Result, bail, ensure};
use regex::Regex;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use zip::ZipArchive;

use crate::catalog::{RuntimeChannelV2, RuntimeManifestV2, ShaderImpactRulesV2};
use crate::saves;
use crate::workspace::{LocalInstallation, WorkspacePaths};

const INSTALL_MARKER_FILE: &str = "bl-install.json";
const MAX_MEMBER_BYTES: u64 = 1024 * 1024 * 1024;

#[derive(Debug, Clone, Copy, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum ShaderImpactLevel {
    Unknown,
    None,
    Partial,
    Full,
}

#[derive(Debug, Clone, Copy, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum InstallMode {
    Full,
    Replace,
    IncrementalUpdate,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ReleaseAssetInfo {
    pub name: String,
    pub size: u64,
    pub download_url: String,
    #[serde(default)]
    pub digest: Option<String>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ReleaseInfo {
    pub tag: String,
    pub name: String,
    pub published_at: String,
    pub body: String,
    pub prerelease: bool,
    pub shader_impact: ShaderImpactLevel,
    pub assets: Vec<ReleaseAssetInfo>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct InstallProgress {
    pub stage: String,
    pub percent: Option<f64>,
    pub bytes: u64,
    pub total: Option<u64>,
    pub message: String,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct InstallOutcome {
    pub installation: LocalInstallation,
    pub backup_id: Option<String>,
    pub sha256: String,
}

#[derive(Debug, Clone)]
pub struct SelectedAssets<'a> {
    pub parts: Vec<&'a ReleaseAssetInfo>,
    pub joined_name: String,
    pub total_size: u64,
    pub checksum_asset: Option<&'a ReleaseAssetInfo>,
    pub format: String,
    pub preserve_paths: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct InstallMarker {
    runtime_id: String,
    channel_id: String,
    tag: String,
    sha256: String,
    installed_unix: u64,
}

pub fn analyze_shader_impact(rules: Option<&ShaderImpactRulesV2>, body: &str) -> ShaderImpactLevel {
    let Some(r) = rules else {
        return ShaderImpactLevel::Unknown;
    };
    let scope = if let Some(pat) = r.scope_regex.as_deref()
        && let Ok(re) = Regex::new(pat)
    {
        body.lines()
            .find(|line| re.is_match(line))
            .unwrap_or(body)
    } else {
        body
    };

    let matches = |pat: Option<&str>| {
        pat.and_then(|p| Regex::new(p).ok())
            .is_some_and(|re| re.is_match(scope))
    };

    if matches(r.full_regex.as_deref()) {
        ShaderImpactLevel::Full
    } else if matches(r.partial_regex.as_deref()) {
        ShaderImpactLevel::Partial
    } else if matches(r.none_regex.as_deref()) {
        ShaderImpactLevel::None
    } else {
        ShaderImpactLevel::Unknown
    }
}

pub fn fetch_releases(manifest: &RuntimeManifestV2) -> Result<Vec<ReleaseInfo>> {
    let url = match manifest.source.provider.as_str() {
        "github" => format!(
            "https://api.github.com/repos/{}/{}/releases?per_page=20",
            manifest.source.owner.trim(),
            manifest.source.repo.trim()
        ),
        "forgejo" => {
            let base = manifest
                .source
                .base_url
                .as_deref()
                .context("forgejo source missing baseUrl")?
                .trim_end_matches('/');
            format!(
                "{base}/api/v1/repos/{}/{}/releases?limit=20",
                manifest.source.owner.trim(),
                manifest.source.repo.trim()
            )
        }
        other => bail!("unsupported release provider '{other}'"),
    };

    let client = reqwest::blocking::Client::builder()
        .user_agent("BeyoundLarp/0.1")
        .timeout(std::time::Duration::from_secs(20))
        .build()?;
    let resp = client.get(&url).send().with_context(|| format!("GET {url}"))?;
    ensure!(
        resp.status().is_success(),
        "HTTP {} fetching releases for {}",
        resp.status().as_u16(),
        manifest.id
    );
    let raw: Vec<serde_json::Value> = resp.json().context("parsing releases JSON")?;
    let impact_rules = manifest
        .changelog
        .as_ref()
        .and_then(|c| c.shader_impact.as_ref());

    let mut releases = Vec::new();
    for item in raw {
        let tag = item
            .get("tag_name")
            .and_then(serde_json::Value::as_str)
            .unwrap_or_default()
            .to_owned();
        if tag.is_empty() {
            continue;
        }
        let name = item
            .get("name")
            .and_then(serde_json::Value::as_str)
            .filter(|s| !s.is_empty())
            .unwrap_or(&tag)
            .to_owned();
        let published_at = item
            .get("published_at")
            .and_then(serde_json::Value::as_str)
            .unwrap_or_default()
            .to_owned();
        let body = item
            .get("body")
            .and_then(serde_json::Value::as_str)
            .unwrap_or_default()
            .to_owned();
        let prerelease = item
            .get("prerelease")
            .and_then(serde_json::Value::as_bool)
            .unwrap_or(false);

        let mut assets = Vec::new();
        if let Some(arr) = item.get("assets").and_then(serde_json::Value::as_array) {
            for a in arr {
                let Some(a_name) = a.get("name").and_then(serde_json::Value::as_str) else {
                    continue;
                };
                let Some(dl) = a
                    .get("browser_download_url")
                    .and_then(serde_json::Value::as_str)
                else {
                    continue;
                };
                let size = a.get("size").and_then(serde_json::Value::as_u64).unwrap_or(0);
                let digest = a
                    .get("digest")
                    .and_then(serde_json::Value::as_str)
                    .map(str::to_owned);
                assets.push(ReleaseAssetInfo {
                    name: a_name.to_owned(),
                    size,
                    download_url: dl.to_owned(),
                    digest,
                });
            }
        }

        releases.push(ReleaseInfo {
            shader_impact: analyze_shader_impact(impact_rules, &body),
            tag,
            name,
            published_at,
            body,
            prerelease,
            assets,
        });
    }

    Ok(releases)
}

pub fn select_release_assets<'a>(
    channel: &RuntimeChannelV2,
    release: &'a ReleaseInfo,
    mode: InstallMode,
) -> Result<SelectedAssets<'a>> {
    let spec = match mode {
        InstallMode::IncrementalUpdate => channel
            .assets
            .update
            .as_ref()
            .context("this channel does not publish incremental UPDATE packages")?,
        InstallMode::Full | InstallMode::Replace => &channel.assets.full,
    };

    let re = Regex::new(&spec.pattern)
        .with_context(|| format!("invalid asset pattern '{}'", spec.pattern))?;
    let primary = release
        .assets
        .iter()
        .find(|a| re.is_match(&a.name))
        .with_context(|| format!("no asset in '{}' matches '{}'", release.tag, spec.pattern))?;

    let (parts, joined_name) = if spec.format == "split-zip" {
        let base_name = primary
            .name
            .strip_suffix(".001")
            .context("split-zip primary asset must end with .001")?;
        let mut collected = Vec::new();
        for idx in 1u32..=999 {
            let expected_name = format!("{base_name}.{idx:03}");
            if let Some(found) = release.assets.iter().find(|a| a.name == expected_name) {
                collected.push(found);
            } else {
                // Ensure no gap after a missing part (e.g. .001, .003)
                let next_name = format!("{base_name}.{:03}", idx + 1);
                if release.assets.iter().any(|a| a.name == next_name) {
                    bail!("split-zip archive has a gap at part '{expected_name}'");
                }
                break;
            }
        }
        (collected, base_name.to_owned())
    } else {
        (vec![primary], primary.name.clone())
    };

    let total_size = parts.iter().map(|p| p.size).sum();
    let checksum_asset = channel.assets.checksums.iter().find_map(|name| {
        release
            .assets
            .iter()
            .find(|a| a.name.eq_ignore_ascii_case(name))
    });

    Ok(SelectedAssets {
        parts,
        joined_name,
        total_size,
        checksum_asset,
        format: spec.format.clone(),
        preserve_paths: spec.preserve_paths.clone(),
    })
}

pub fn parse_sha256_from_checksums(text: &str, asset_name: &str) -> Option<String> {
    let hex_re = Regex::new(r"^[0-9a-fA-F]{64}$").expect("valid hex regex");
    let lower_target = asset_name.to_ascii_lowercase();
    let lines: Vec<&str> = text.lines().map(str::trim).filter(|l| !l.is_empty()).collect();

    for line in &lines {
        let mut parts = line.split_whitespace();
        let Some(hash) = parts.next() else { continue };
        if !hex_re.is_match(hash) {
            continue;
        }
        if let Some(raw_name) = parts.next() {
            let clean = raw_name.trim_start_matches('*');
            let base = Path::new(clean)
                .file_name()
                .and_then(|n| n.to_str())
                .unwrap_or(clean);
            if base.eq_ignore_ascii_case(&lower_target) || clean.eq_ignore_ascii_case(&lower_target) {
                return Some(hash.to_ascii_lowercase());
            }
        }
    }

    if lines.len() == 1 && hex_re.is_match(lines[0]) {
        return Some(lines[0].to_ascii_lowercase());
    }
    None
}

fn resolve_expected_sha256(selected: &SelectedAssets<'_>) -> Result<String> {
    if selected.parts.len() == 1
        && let Some(digest) = selected.parts[0].digest.as_deref()
        && let Some(hex) = digest.strip_prefix("sha256:")
        && hex.len() == 64
    {
        return Ok(hex.to_ascii_lowercase());
    }

    let checksum = selected
        .checksum_asset
        .context("release does not provide a SHA-256 checksum; refusing unverified install")?;

    let client = reqwest::blocking::Client::builder()
        .user_agent("BeyoundLarp/0.1")
        .timeout(std::time::Duration::from_secs(20))
        .build()?;
    let resp = client.get(&checksum.download_url).send()?;
    ensure!(resp.status().is_success(), "HTTP {} downloading checksum asset", resp.status().as_u16());
    let text = resp.text()?;
    parse_sha256_from_checksums(&text, &selected.joined_name).with_context(|| {
        format!(
            "checksum asset '{}' does not contain SHA-256 for '{}'",
            checksum.name, selected.joined_name
        )
    })
}

fn download_resumable(
    client: &reqwest::blocking::Client,
    url: &str,
    dest_part: &Path,
    emit: &(dyn Fn(InstallProgress) + Send + Sync),
    bytes_before: u64,
    total_all: u64,
) -> Result<()> {
    let existing_len = fs::metadata(dest_part).map(|m| m.len()).unwrap_or(0);
    let mut req = client.get(url);
    if existing_len > 0 {
        req = req.header(reqwest::header::RANGE, format!("bytes={existing_len}-"));
    }

    let mut resp = req.send().with_context(|| format!("GET {url}"))?;
    let resuming = resp.status() == reqwest::StatusCode::PARTIAL_CONTENT;
    ensure!(
        resp.status().is_success(),
        "HTTP {} downloading {url}",
        resp.status().as_u16()
    );

    let (mut file, mut written) = if resuming {
        let f = OpenOptions::new().append(true).open(dest_part)?;
        (f, existing_len)
    } else {
        let f = File::create(dest_part)?;
        (f, 0u64)
    };

    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = resp.read(&mut buf)?;
        if n == 0 {
            break;
        }
        file.write_all(&buf[..n])?;
        written = written.saturating_add(n as u64);
        let done_all = bytes_before.saturating_add(written);
        if done_all.is_multiple_of(512 * 1024) || (total_all > 0 && done_all >= total_all) {
            let pct = if total_all > 0 {
                Some(((done_all as f64 / total_all as f64) * 100.0).min(100.0))
            } else {
                None
            };
            emit(InstallProgress {
                stage: "downloading".to_owned(),
                percent: pct,
                bytes: done_all,
                total: (total_all > 0).then_some(total_all),
                message: format!("Downloading... ({})", done_all / 1024),
            });
        }
    }
    file.flush()?;
    drop(file);
    Ok(())
}

pub fn extract_zip_safe(zip_path: &Path, dest_dir: &Path) -> Result<()> {
    fs::create_dir_all(dest_dir)?;
    let canon_dest = fs::canonicalize(dest_dir)?;
    let file = File::open(zip_path)?;
    let mut archive = ZipArchive::new(file).context("opening downloaded ZIP archive")?;

    for idx in 0..archive.len() {
        let entry = archive.by_index(idx)?;
        let Some(rel) = sanitize_zip_path(entry.name()) else {
            continue;
        };
        let target = canon_dest.join(&rel);
        ensure!(
            target.starts_with(&canon_dest),
            "ZIP entry '{}' escapes staging directory",
            entry.name()
        );
        if entry.is_dir() {
            fs::create_dir_all(&target)?;
            continue;
        }
        ensure!(
            entry.size() <= MAX_MEMBER_BYTES,
            "ZIP entry '{}' exceeds size limit",
            entry.name()
        );
        if let Some(parent) = target.parent() {
            fs::create_dir_all(parent)?;
        }
        let mut out = File::create(&target)?;
        std::io::copy(&mut entry.take(MAX_MEMBER_BYTES + 1), &mut out)?;
        out.flush()?;
        drop(out);
    }
    Ok(())
}

fn sanitize_zip_path(raw: &str) -> Option<PathBuf> {
    let normalized = raw.replace('\\', "/");
    let p = Path::new(&normalized);
    let mut clean = PathBuf::new();
    for comp in p.components() {
        match comp {
            Component::Normal(seg) => clean.push(seg),
            Component::CurDir => {}
            Component::ParentDir | Component::RootDir | Component::Prefix(_) => return None,
        }
    }
    (!clean.as_os_str().is_empty()).then_some(clean)
}

fn is_preserved_path(relative: &str, patterns: &[String]) -> bool {
    let norm = relative.replace('\\', "/").to_ascii_lowercase();
    for raw in patterns {
        let p = raw.replace('\\', "/").to_ascii_lowercase();
        if let Some(prefix) = p.strip_suffix("/**") {
            if norm == prefix || norm.starts_with(&format!("{prefix}/")) {
                return true;
            }
        } else if norm == p {
            return true;
        }
    }
    false
}

pub fn apply_incremental_overlay(
    payload_root: &Path,
    target_root: &Path,
    preserve_paths: &[String],
    primary_exec_rel: Option<&str>,
    rollback_dir: &Path,
) -> Result<()> {
    fs::create_dir_all(rollback_dir)?;
    let mut files: Vec<String> = Vec::new();
    collect_relative_files(payload_root, payload_root, &mut files)?;

    // Put primary executable first so an in-use lock aborts before altering other files.
    if let Some(exec_rel) = primary_exec_rel {
        let exec_norm = exec_rel.replace('\\', "/").to_ascii_lowercase();
        files.sort_by_key(|f| f.replace('\\', "/").to_ascii_lowercase() != exec_norm);
    }

    let mut applied: Vec<(String, bool)> = Vec::new(); // (relative, had_original)
    for rel in files {
        if is_preserved_path(&rel, preserve_paths) {
            continue;
        }
        let src = payload_root.join(&rel);
        let dst = target_root.join(&rel);
        let backup = rollback_dir.join(&rel);
        let had_original = dst.is_file();

        if had_original {
            if let Some(bp) = backup.parent() {
                fs::create_dir_all(bp)?;
            }
            if let Err(err) = fs::copy(&dst, &backup) {
                rollback_overlay(target_root, rollback_dir, &applied);
                return Err(err).with_context(|| format!("backing up '{rel}' for rollback"));
            }
        }

        if let Some(dp) = dst.parent() {
            fs::create_dir_all(dp)?;
        }
        if let Err(err) = fs::copy(&src, &dst) {
            rollback_overlay(target_root, rollback_dir, &applied);
            return Err(err).with_context(|| format!("applying overlay file '{rel}'"));
        }
        applied.push((rel, had_original));
    }

    Ok(())
}

fn rollback_overlay(target_root: &Path, rollback_dir: &Path, applied: &[(String, bool)]) {
    for (rel, had_original) in applied.iter().rev() {
        let dst = target_root.join(rel);
        if *had_original {
            let backup = rollback_dir.join(rel);
            let _ = fs::copy(&backup, &dst);
        } else {
            let _ = fs::remove_file(&dst);
        }
    }
}

fn collect_relative_files(root: &Path, current: &Path, out: &mut Vec<String>) -> Result<()> {
    for entry in fs::read_dir(current)? {
        let entry = entry?;
        let p = entry.path();
        if p.is_dir() {
            collect_relative_files(root, &p, out)?;
        } else if p.is_file() {
            let rel = p
                .strip_prefix(root)?
                .to_string_lossy()
                .replace('\\', "/");
            out.push(rel);
        }
    }
    Ok(())
}

fn find_payload_root(extract_dir: &Path, candidates: &[&str]) -> Option<PathBuf> {
    if candidates.iter().any(|c| extract_dir.join(c).is_file()) {
        return Some(extract_dir.to_path_buf());
    }
    if let Ok(entries) = fs::read_dir(extract_dir) {
        let dirs: Vec<PathBuf> = entries
            .filter_map(Result::ok)
            .map(|e| e.path())
            .filter(|p| p.is_dir())
            .collect();
        if dirs.len() == 1 && candidates.iter().any(|c| dirs[0].join(c).is_file()) {
            return Some(dirs[0].clone());
        }
    }
    None
}

#[allow(clippy::too_many_arguments)]
pub fn install_release_transactional(
    paths: &WorkspacePaths,
    manifest: &RuntimeManifestV2,
    channel_id: &str,
    release: &ReleaseInfo,
    mode: InstallMode,
    active_save_profile: &str,
    base_installation: Option<&LocalInstallation>,
    emit: &(dyn Fn(InstallProgress) + Send + Sync),
) -> Result<InstallOutcome> {
    let channel = manifest
        .channels
        .iter()
        .find(|c| c.id == channel_id)
        .with_context(|| format!("unknown channel '{channel_id}'"))?;
    let selected = select_release_assets(channel, release, mode)?;
    let expected_sha = resolve_expected_sha256(&selected)?;

    let staging_dir = paths
        .staging_dir()
        .join(format!("{}-{}-{}", manifest.id, sanitize_seg(&release.tag), now_unix()));
    fs::create_dir_all(&staging_dir)?;

    let client = reqwest::blocking::Client::builder()
        .user_agent("BeyoundLarp/0.1")
        .timeout(std::time::Duration::from_secs(600))
        .build()?;

    let joined_path = staging_dir.join(&selected.joined_name);
    let mut bytes_before = 0u64;
    if selected.parts.len() == 1 {
        let part_path = staging_dir.join(format!("{}.part", selected.joined_name));
        download_resumable(
            &client,
            &selected.parts[0].download_url,
            &part_path,
            emit,
            0,
            selected.total_size,
        )?;
        fs::rename(&part_path, &joined_path)?;
    } else {
        let mut joined = File::create(&joined_path)?;
        for part in &selected.parts {
            let part_path = staging_dir.join(format!("{}.part", part.name));
            download_resumable(
                &client,
                &part.download_url,
                &part_path,
                emit,
                bytes_before,
                selected.total_size,
            )?;
            let mut pf = File::open(&part_path)?;
            std::io::copy(&mut pf, &mut joined)?;
            drop(pf);
            let _ = fs::remove_file(&part_path);
            bytes_before = bytes_before.saturating_add(part.size);
        }
        joined.flush()?;
        drop(joined);
    }

    emit(InstallProgress {
        stage: "verifying".to_owned(),
        percent: Some(100.0),
        bytes: selected.total_size,
        total: (selected.total_size > 0).then_some(selected.total_size),
        message: "Verifying SHA-256...".to_owned(),
    });
    let actual_sha = hash_file_sha256(&joined_path)?;
    ensure!(
        actual_sha.eq_ignore_ascii_case(&expected_sha),
        "SHA-256 mismatch for '{}': expected {expected_sha}, got {actual_sha}",
        selected.joined_name
    );

    // Mandatory pre-update snapshot before Replace or IncrementalUpdate.
    let backup_id = if matches!(mode, InstallMode::Replace | InstallMode::IncrementalUpdate) {
        emit(InstallProgress {
            stage: "backup".to_owned(),
            percent: None,
            bytes: 0,
            total: None,
            message: "Backing up Save Vault...".to_owned(),
        });
        saves::create_backup(
            paths,
            &manifest.isolation.title_id,
            active_save_profile,
            "Before runtime update",
        )?
        .map(|b| b.id)
    } else {
        None
    };

    emit(InstallProgress {
        stage: "extracting".to_owned(),
        percent: None,
        bytes: 0,
        total: None,
        message: "Extracting package...".to_owned(),
    });
    let extract_dir = staging_dir.join("extracted");
    if selected.format == "single-exe" {
        fs::create_dir_all(&extract_dir)?;
        fs::copy(&joined_path, extract_dir.join(&selected.joined_name))?;
    } else {
        extract_zip_safe(&joined_path, &extract_dir)?;
    }

    let exec_candidates = manifest.launch.primary.declared_executables();
    let payload_root = find_payload_root(&extract_dir, &exec_candidates).with_context(|| {
        format!(
            "package '{}' does not contain expected executable ({})",
            selected.joined_name,
            exec_candidates.join(", ")
        )
    })?;

    let target_dir = paths
        .runtimes_dir()
        .join(&manifest.id)
        .join(sanitize_seg(channel_id))
        .join(sanitize_seg(&release.tag));

    let install_root = if mode == InstallMode::IncrementalUpdate {
        let base = base_installation.context("incremental update requires a base installation")?;
        let base_path = PathBuf::from(&base.root_path);
        let rollback_dir = staging_dir.join("rollback");
        let primary_exe = exec_candidates.first().copied();
        apply_incremental_overlay(
            &payload_root,
            &base_path,
            &selected.preserve_paths,
            primary_exe,
            &rollback_dir,
        )?;
        base_path
    } else {
        if let Some(parent) = target_dir.parent() {
            fs::create_dir_all(parent)?;
        }
        if target_dir.exists() {
            fs::remove_dir_all(&target_dir)?;
        }
        if fs::rename(&payload_root, &target_dir).is_err() {
            saves::copy_tree(&payload_root, &target_dir)?;
        }
        let marker = InstallMarker {
            runtime_id: manifest.id.clone(),
            channel_id: channel_id.to_owned(),
            tag: release.tag.clone(),
            sha256: actual_sha.clone(),
            installed_unix: now_unix(),
        };
        fs::write(
            target_dir.join(INSTALL_MARKER_FILE),
            serde_json::to_vec_pretty(&marker)?,
        )?;

        if mode == InstallMode::Replace
            && let Some(old) = base_installation
            && old.managed
            && Path::new(&old.root_path) != target_dir
        {
            let _ = uninstall_managed_installation(paths, old);
        }
        target_dir
    };

    let _ = fs::remove_dir_all(&staging_dir);

    let id = crate::workspace::make_installation_id(&manifest.id, &install_root);
    let installation = LocalInstallation {
        id,
        display_name: format!("{} {}", manifest.short_name, release.tag),
        root_path: install_root.to_string_lossy().to_string(),
        runtime_id: manifest.id.clone(),
        detected_version: Some(release.tag.clone()),
        managed: true,
        channel_id: Some(channel_id.to_owned()),
    };

    emit(InstallProgress {
        stage: "done".to_owned(),
        percent: Some(100.0),
        bytes: selected.total_size,
        total: (selected.total_size > 0).then_some(selected.total_size),
        message: "Installed.".to_owned(),
    });

    Ok(InstallOutcome {
        installation,
        backup_id,
        sha256: actual_sha,
    })
}

pub fn uninstall_managed_installation(
    paths: &WorkspacePaths,
    installation: &LocalInstallation,
) -> Result<()> {
    ensure!(installation.managed, "refusing to delete an external user folder");
    let runtimes_root = fs::canonicalize(paths.runtimes_dir())
        .with_context(|| "managed runtimes directory does not exist")?;
    let target = fs::canonicalize(&installation.root_path)
        .with_context(|| format!("installation folder '{}' not found", installation.root_path))?;
    ensure!(
        target.starts_with(&runtimes_root) && target != runtimes_root,
        "refusing to delete path outside managed runtimes directory: {}",
        target.display()
    );
    fs::remove_dir_all(&target)?;
    Ok(())
}

fn hash_file_sha256(path: &Path) -> Result<String> {
    let mut f = File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = f.read(&mut buf)?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    Ok(format!("{:x}", hasher.finalize()))
}

fn sanitize_seg(raw: &str) -> String {
    raw.chars()
        .map(|c| if c.is_ascii_alphanumeric() || c == '.' || c == '-' || c == '_' { c } else { '_' })
        .collect()
}

fn now_unix() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

#[allow(dead_code)]
fn _keep_btreemap_used(_: BTreeMap<String, String>) {}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::{default_catalog_dir, load_catalog_from_dir};

    fn temp_dir(label: &str) -> PathBuf {
        let nanos = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos();
        let path = std::env::temp_dir().join(format!("bl-inst-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn parses_sha256sums_in_multiple_formats() {
        let h = "a".repeat(64);
        let text = format!("{h}  vodka-win64.zip\n{h} *other.zip\n");
        assert_eq!(parse_sha256_from_checksums(&text, "vodka-win64.zip"), Some(h.clone()));
        assert_eq!(parse_sha256_from_checksums(&h, "single.exe"), Some(h));
        assert_eq!(parse_sha256_from_checksums(&text, "missing.zip"), None);
    }

    #[test]
    fn selects_split_zip_parts_and_detects_gaps() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).unwrap();
        let bogdy = &catalog.iter().find(|r| r.manifest.id == "victory-bogdy").unwrap().manifest;
        let ch = &bogdy.channels[0];

        let release = ReleaseInfo {
            tag: "v1.0.0".to_owned(),
            name: "v1.0.0".to_owned(),
            published_at: String::new(),
            body: String::new(),
            prerelease: false,
            shader_impact: ShaderImpactLevel::Unknown,
            assets: vec![
                ReleaseAssetInfo { name: "victory-bogdy-v1.0.0-windows-x64-amd.zip.001".to_owned(), size: 100, download_url: "u1".to_owned(), digest: None },
                ReleaseAssetInfo { name: "victory-bogdy-v1.0.0-windows-x64-amd.zip.002".to_owned(), size: 50, download_url: "u2".to_owned(), digest: None },
                ReleaseAssetInfo { name: "SHA256SUMS.txt".to_owned(), size: 10, download_url: "us".to_owned(), digest: None },
            ],
        };
        let sel = select_release_assets(ch, &release, InstallMode::Full).unwrap();
        assert_eq!(sel.parts.len(), 2);
        assert_eq!(sel.total_size, 150);
        assert_eq!(sel.joined_name, "victory-bogdy-v1.0.0-windows-x64-amd.zip");

        let gapped = ReleaseInfo {
            assets: vec![
                ReleaseAssetInfo { name: "victory-bogdy-v1.0.0-windows-x64-amd.zip.001".to_owned(), size: 100, download_url: "u1".to_owned(), digest: None },
                ReleaseAssetInfo { name: "victory-bogdy-v1.0.0-windows-x64-amd.zip.003".to_owned(), size: 50, download_url: "u3".to_owned(), digest: None },
            ],
            ..release
        };
        assert!(select_release_assets(ch, &gapped, InstallMode::Full).is_err());
    }

    #[test]
    fn incremental_overlay_preserves_user_env_and_sanitizes_zipslip() {
        let payload = temp_dir("payload");
        let target = temp_dir("target");
        let rollback = temp_dir("rollback");

        fs::write(target.join("user.env"), "LARP_USER=keep\n").unwrap();
        fs::write(target.join("app.exe"), b"old-exe").unwrap();
        fs::write(payload.join("user.env"), "LARP_USER=overwrite\n").unwrap();
        fs::write(payload.join("app.exe"), b"new-exe").unwrap();
        fs::write(payload.join("extra.dll"), b"new-dll").unwrap();

        apply_incremental_overlay(
            &payload,
            &target,
            &["user.env".to_owned(), "data/**".to_owned()],
            Some("app.exe"),
            &rollback,
        )
        .unwrap();

        assert_eq!(fs::read_to_string(target.join("user.env")).unwrap(), "LARP_USER=keep\n");
        assert_eq!(fs::read(target.join("app.exe")).unwrap(), b"new-exe");
        assert_eq!(fs::read(target.join("extra.dll")).unwrap(), b"new-dll");
        assert!(sanitize_zip_path("../evil.exe").is_none());
        assert!(sanitize_zip_path("bin/larp.exe").is_some());

        let _ = fs::remove_dir_all(&payload);
        let _ = fs::remove_dir_all(&target);
        let _ = fs::remove_dir_all(&rollback);
    }

    #[test]
    fn refuses_uninstalling_external_or_escaped_path() {
        let ws = temp_dir("ws-uninst");
        let ext = temp_dir("ext-uninst");
        let paths = WorkspacePaths::from_root(ws.clone());
        fs::create_dir_all(paths.runtimes_dir()).unwrap();

        let fake_ext = LocalInstallation {
            id: "ext-1".to_owned(),
            display_name: "External".to_owned(),
            root_path: ext.to_string_lossy().to_string(),
            runtime_id: "vodka".to_owned(),
            detected_version: None,
            managed: false,
            channel_id: None,
        };
        assert!(uninstall_managed_installation(&paths, &fake_ext).is_err());

        let fake_escape = LocalInstallation {
            managed: true,
            ..fake_ext
        };
        assert!(uninstall_managed_installation(&paths, &fake_escape).is_err());
        assert!(ext.is_dir());

        let _ = fs::remove_dir_all(&ws);
        let _ = fs::remove_dir_all(&ext);
    }
}
