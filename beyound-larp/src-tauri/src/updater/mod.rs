use std::fs::{self, File};
use std::io::{Read, Write};
use std::path::Path;

use anyhow::{Context, Result, bail, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};

use crate::saves::validate_profile_name;
use crate::workspace::WorkspacePaths;

const RELEASES_API_URL: &str =
    "https://api.github.com/repos/manoel0810/LL/releases?per_page=10";
const TAG_PREFIX: &str = "beyound-larp-v";

#[derive(Debug, Clone, Deserialize, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct SelfUpdateInfo {
    pub current_version: String,
    pub latest_version: String,
    pub tag: String,
    pub name: String,
    pub published_at: String,
    pub body: String,
    pub asset_name: String,
    pub download_url: String,
    pub sha256: String,
    pub has_update: bool,
}

pub fn parse_semver(raw: &str) -> Option<(u64, u64, u64)> {
    let trimmed = raw
        .trim()
        .strip_prefix(TAG_PREFIX)
        .or_else(|| raw.trim().strip_prefix('v'))
        .or_else(|| raw.trim().strip_prefix('V'))
        .unwrap_or_else(|| raw.trim());
    let core = trimmed.split(['-', '+']).next()?;
    let mut parts = core.split('.');
    let major = parts.next()?.parse().ok()?;
    let minor = parts.next()?.parse().ok()?;
    let patch = parts.next()?.parse().ok()?;
    Some((major, minor, patch))
}

pub fn is_newer_version(current: &str, candidate: &str) -> bool {
    match (parse_semver(current), parse_semver(candidate)) {
        (Some(cur), Some(cand)) => cand > cur,
        _ => false,
    }
}

fn expected_platform_asset_suffix() -> &'static str {
    if cfg!(windows) {
        "windows-x64.zip"
    } else if cfg!(target_os = "macos") {
        "macos-universal.tar.gz"
    } else {
        "linux-x64.tar.gz"
    }
}

fn parse_sha256_from_sums(sums_text: &str, asset_name: &str) -> Option<String> {
    for line in sums_text.lines() {
        let mut parts = line.split_whitespace();
        let Some(hash) = parts.next() else {
            continue;
        };
        let Some(file) = parts.next() else {
            continue;
        };
        let clean_file = file.trim_start_matches('*');
        if (clean_file.eq_ignore_ascii_case(asset_name)
            || Path::new(clean_file)
                .file_name()
                .and_then(|n| n.to_str())
                .is_some_and(|n| n.eq_ignore_ascii_case(asset_name)))
            && hash.len() == 64
            && hash.chars().all(|c| c.is_ascii_hexdigit())
        {
            return Some(hash.to_ascii_lowercase());
        }
    }
    None
}

fn build_client() -> Result<reqwest::blocking::Client> {
    reqwest::blocking::Client::builder()
        .user_agent("BeyoundLarp/0.1")
        .timeout(std::time::Duration::from_secs(30))
        .build()
        .context("building HTTP client for self-update")
}

pub fn check_self_update(current_version: &str) -> Result<SelfUpdateInfo> {
    let client = build_client()?;
    let resp = client
        .get(RELEASES_API_URL)
        .header(reqwest::header::ACCEPT, "application/vnd.github+json")
        .send()
        .context("fetching GitHub releases for Beyound Larp")?;
    ensure!(
        resp.status().is_success(),
        "GitHub releases returned HTTP {}",
        resp.status().as_u16()
    );

    let list: Vec<serde_json::Value> = resp.json().context("parsing GitHub releases JSON")?;
    let suffix = expected_platform_asset_suffix();

    for release in list {
        let tag = release
            .get("tag_name")
            .and_then(serde_json::Value::as_str)
            .unwrap_or_default();
        if !tag.starts_with(TAG_PREFIX) {
            continue;
        }
        let Some(assets) = release.get("assets").and_then(serde_json::Value::as_array) else {
            continue;
        };
        let matched = assets.iter().find(|a| {
            a.get("name")
                .and_then(serde_json::Value::as_str)
                .is_some_and(|n| n.ends_with(suffix))
        });
        let Some(asset) = matched else {
            continue;
        };
        let asset_name = asset
            .get("name")
            .and_then(serde_json::Value::as_str)
            .unwrap_or_default()
            .to_owned();
        let download_url = asset
            .get("browser_download_url")
            .and_then(serde_json::Value::as_str)
            .unwrap_or_default()
            .to_owned();
        if asset_name.is_empty() || download_url.is_empty() {
            continue;
        }

        let mut sha256 = asset
            .get("digest")
            .and_then(serde_json::Value::as_str)
            .and_then(|d| d.strip_prefix("sha256:"))
            .map(|h| h.trim().to_ascii_lowercase())
            .filter(|h| h.len() == 64 && h.chars().all(|c| c.is_ascii_hexdigit()));

        if sha256.is_none()
            && let Some(sums_url) = assets.iter().find_map(|a| {
                let n = a.get("name").and_then(serde_json::Value::as_str)?;
                if n.eq_ignore_ascii_case("SHA256SUMS.txt") {
                    a.get("browser_download_url")
                        .and_then(serde_json::Value::as_str)
                } else {
                    None
                }
            })
            && let Ok(sums_resp) = client.get(sums_url).send()
            && sums_resp.status().is_success()
            && let Ok(sums_text) = sums_resp.text()
        {
            sha256 = parse_sha256_from_sums(&sums_text, &asset_name);
        }

        let Some(verified_sha) = sha256 else {
            bail!("Release '{tag}' does not provide a SHA-256 digest for {asset_name}.");
        };

        let latest_version = tag
            .strip_prefix(TAG_PREFIX)
            .unwrap_or(tag)
            .to_owned();

        return Ok(SelfUpdateInfo {
            current_version: current_version.to_owned(),
            has_update: is_newer_version(current_version, &latest_version),
            latest_version,
            tag: tag.to_owned(),
            name: release
                .get("name")
                .and_then(serde_json::Value::as_str)
                .filter(|s| !s.is_empty())
                .unwrap_or(tag)
                .to_owned(),
            published_at: release
                .get("published_at")
                .and_then(serde_json::Value::as_str)
                .unwrap_or_default()
                .to_owned(),
            body: release
                .get("body")
                .and_then(serde_json::Value::as_str)
                .unwrap_or_default()
                .to_owned(),
            asset_name,
            download_url,
            sha256: verified_sha,
        });
    }

    Ok(SelfUpdateInfo {
        current_version: current_version.to_owned(),
        latest_version: current_version.to_owned(),
        tag: format!("{TAG_PREFIX}{current_version}"),
        name: String::new(),
        published_at: String::new(),
        body: String::new(),
        asset_name: String::new(),
        download_url: String::new(),
        sha256: String::new(),
        has_update: false,
    })
}

pub fn stage_self_update(paths: &WorkspacePaths, info: &SelfUpdateInfo) -> Result<String> {
    ensure!(
        info.sha256.len() == 64 && info.sha256.chars().all(|c| c.is_ascii_hexdigit()),
        "valid SHA-256 digest is required to stage self-update"
    );
    let safe_tag = validate_profile_name(&info.tag.replace('.', "-"))?;
    let file_name = Path::new(&info.asset_name)
        .file_name()
        .context("invalid self-update asset name")?;
    ensure!(
        file_name == Path::new(&info.asset_name).as_os_str(),
        "invalid self-update asset filename"
    );

    let dest_dir = paths.staging_dir().join("self-update").join(safe_tag);
    fs::create_dir_all(&dest_dir)
        .with_context(|| format!("creating self-update staging dir {}", dest_dir.display()))?;
    let final_path = dest_dir.join(file_name);
    let tmp_path = dest_dir.join(format!("{}.part", file_name.to_string_lossy()));

    let client = build_client()?;
    let mut resp = client
        .get(&info.download_url)
        .send()
        .with_context(|| format!("downloading {}", info.download_url))?;
    ensure!(
        resp.status().is_success(),
        "download failed with HTTP {}",
        resp.status().as_u16()
    );

    let mut hasher = Sha256::new();
    {
        let mut out = File::create(&tmp_path)
            .with_context(|| format!("creating {}", tmp_path.display()))?;
        let mut buf = [0u8; 64 * 1024];
        loop {
            let n = resp.read(&mut buf).context("reading self-update stream")?;
            if n == 0 {
                break;
            }
            hasher.update(&buf[..n]);
            out.write_all(&buf[..n])?;
        }
    }

    let digest = hasher.finalize();
    let mut actual_sha = String::with_capacity(64);
    for b in digest {
        use std::fmt::Write;
        let _ = write!(&mut actual_sha, "{b:02x}");
    }

    if !actual_sha.eq_ignore_ascii_case(&info.sha256) {
        let _ = fs::remove_file(&tmp_path);
        bail!(
            "SHA-256 mismatch for self-update {}: expected {}, got {}",
            info.asset_name,
            info.sha256,
            actual_sha
        );
    }

    fs::rename(&tmp_path, &final_path).with_context(|| {
        format!(
            "moving staged self-update {} -> {}",
            tmp_path.display(),
            final_path.display()
        )
    })?;

    Ok(final_path.to_string_lossy().to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn compares_semver_versions_correctly() {
        assert_eq!(parse_semver("0.1.0"), Some((0, 1, 0)));
        assert_eq!(parse_semver("v1.2.3"), Some((1, 2, 3)));
        assert_eq!(parse_semver("beyound-larp-v2.10.4"), Some((2, 10, 4)));
        assert_eq!(parse_semver("beyound-larp-v0.2.0-beta.1"), Some((0, 2, 0)));
        assert!(is_newer_version("0.1.0", "0.2.0"));
        assert!(is_newer_version("0.1.0", "beyound-larp-v0.1.1"));
        assert!(is_newer_version("0.9.9", "1.0.0"));
        assert!(!is_newer_version("0.2.0", "0.2.0"));
        assert!(!is_newer_version("1.0.0", "0.9.9"));
        assert!(!is_newer_version("invalid", "0.2.0"));
    }
}
