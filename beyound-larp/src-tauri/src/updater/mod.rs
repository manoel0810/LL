use std::fs::{self, File};
use std::io::{Read, Write};
use std::path::{Component, Path, PathBuf};
use std::process::{Command, Stdio};

use anyhow::{Context, Result, bail, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use zip::ZipArchive;

use crate::platform;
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

pub fn is_dev_build_dir(install_dir: &Path) -> bool {
    let lower = install_dir
        .to_string_lossy()
        .replace('\\', "/")
        .to_ascii_lowercase();
    lower.contains("src-tauri/target/debug") || lower.contains("src-tauri/target/release")
}

pub fn validate_archive_entry_path(raw: &str) -> Result<PathBuf> {
    ensure!(!raw.contains('\0'), "archive entry contains null byte");
    let normalized = raw.replace('\\', "/");
    let mut trimmed = normalized.as_str();
    while let Some(rest) = trimmed.strip_prefix("./") {
        trimmed = rest;
    }
    ensure!(
        !trimmed.is_empty() && trimmed != ".",
        "archive entry path is empty"
    );
    ensure!(
        !trimmed.starts_with('/'),
        "archive entry '{}' must be relative",
        raw
    );
    let path = Path::new(trimmed);
    ensure!(
        !path.is_absolute(),
        "archive entry '{}' must be relative",
        raw
    );

    let mut clean = PathBuf::new();
    for comp in path.components() {
        match comp {
            Component::Normal(part) => clean.push(part),
            Component::CurDir => {}
            Component::ParentDir | Component::RootDir | Component::Prefix(_) => {
                bail!("archive entry '{}' escapes extraction directory", raw);
            }
        }
    }
    ensure!(
        !clean.as_os_str().is_empty(),
        "archive entry '{}' resolved to empty path",
        raw
    );
    Ok(clean)
}

pub fn extract_zip_safely(archive_path: &Path, dest_dir: &Path) -> Result<()> {
    fs::create_dir_all(dest_dir)
        .with_context(|| format!("creating extraction dir {}", dest_dir.display()))?;
    let file = File::open(archive_path)
        .with_context(|| format!("opening zip archive {}", archive_path.display()))?;
    let mut archive = ZipArchive::new(file).context("reading self-update zip archive")?;

    for i in 0..archive.len() {
        let mut entry = archive.by_index(i)?;
        let raw_name = entry.name().to_owned();
        let trimmed = raw_name.replace('\\', "/");
        if trimmed.is_empty() || trimmed == "." || trimmed == "./" {
            continue;
        }
        let rel = validate_archive_entry_path(&raw_name)?;
        let out_path = dest_dir.join(rel);

        if entry.is_dir() {
            fs::create_dir_all(&out_path)?;
        } else {
            if let Some(parent) = out_path.parent() {
                fs::create_dir_all(parent)?;
            }
            let mut out = File::create(&out_path)
                .with_context(|| format!("extracting {}", out_path.display()))?;
            std::io::copy(&mut entry, &mut out)?;
        }
    }
    Ok(())
}

fn extract_tar_gz_safely(archive_path: &Path, dest_dir: &Path) -> Result<()> {
    fs::create_dir_all(dest_dir)
        .with_context(|| format!("creating extraction dir {}", dest_dir.display()))?;

    let list_out = Command::new("tar")
        .arg("-tzf")
        .arg(archive_path)
        .output()
        .context("listing self-update tar.gz entries")?;
    ensure!(
        list_out.status.success(),
        "failed to list tar.gz archive (exit {:?})",
        list_out.status.code()
    );

    let listing = String::from_utf8_lossy(&list_out.stdout);
    for line in listing.lines() {
        let trimmed = line.trim();
        if trimmed.is_empty() || trimmed == "." || trimmed == "./" {
            continue;
        }
        validate_archive_entry_path(trimmed)?;
    }

    let extract_status = Command::new("tar")
        .arg("-xzf")
        .arg(archive_path)
        .arg("-C")
        .arg(dest_dir)
        .status()
        .context("extracting self-update tar.gz archive")?;
    ensure!(
        extract_status.success(),
        "failed to extract tar.gz archive (exit {:?})",
        extract_status.code()
    );
    Ok(())
}

fn escape_ps_single_quoted(value: &str) -> String {
    value.replace('\'', "''")
}

fn escape_sh_single_quoted(value: &str) -> String {
    value.replace('\'', r"'\''")
}

pub fn build_windows_apply_script(
    pid: u32,
    payload_dir: &Path,
    install_dir: &Path,
    exe_name: &str,
    stage_root: &Path,
) -> String {
    let payload = escape_ps_single_quoted(&platform::strip_verbatim_prefix(payload_dir).to_string_lossy());
    let install = escape_ps_single_quoted(&platform::strip_verbatim_prefix(install_dir).to_string_lossy());
    let exe = escape_ps_single_quoted(exe_name);
    let stage = escape_ps_single_quoted(&platform::strip_verbatim_prefix(stage_root).to_string_lossy());

    format!(
        "$ErrorActionPreference = 'Stop'\n\
         $pidToWait = {pid}\n\
         $payload = '{payload}'\n\
         $install = '{install}'\n\
         $exePath = Join-Path $install '{exe}'\n\
         $stage = '{stage}'\n\
         $deadline = (Get-Date).AddSeconds(30)\n\
         while ((Get-Date) -lt $deadline) {{\n\
           if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}\n\
           Start-Sleep -Milliseconds 200\n\
         }}\n\
         for ($i = 0; $i -lt 15; $i++) {{\n\
           try {{\n\
             New-Item -ItemType Directory -Force -Path $install | Out-Null\n\
             Copy-Item -Path (Join-Path $payload '*') -Destination $install -Recurse -Force\n\
             break\n\
           }} catch {{\n\
             if ($i -eq 14) {{ throw }}\n\
             Start-Sleep -Milliseconds 300\n\
           }}\n\
         }}\n\
         Start-Process -FilePath $exePath -WorkingDirectory $install\n\
         Remove-Item -Path $stage -Recurse -Force -ErrorAction SilentlyContinue\n"
    )
}

pub fn build_unix_apply_script(
    pid: u32,
    payload_dir: &Path,
    install_dir: &Path,
    exe_name: &str,
    stage_root: &Path,
) -> String {
    let payload = escape_sh_single_quoted(&payload_dir.to_string_lossy());
    let install = escape_sh_single_quoted(&install_dir.to_string_lossy());
    let exe = escape_sh_single_quoted(exe_name);
    let stage = escape_sh_single_quoted(&stage_root.to_string_lossy());

    format!(
        "#!/bin/sh\n\
         set -e\n\
         PID={pid}\n\
         PAYLOAD='{payload}'\n\
         INSTALL='{install}'\n\
         EXE=\"$INSTALL/{exe}\"\n\
         STAGE='{stage}'\n\
         i=0\n\
         while kill -0 \"$PID\" 2>/dev/null && [ \"$i\" -lt 150 ]; do\n\
           sleep 0.2\n\
           i=$((i + 1))\n\
         done\n\
         mkdir -p \"$INSTALL\"\n\
         cp -rf \"$PAYLOAD\"/. \"$INSTALL\"/\n\
         chmod +x \"$EXE\" || true\n\
         nohup \"$EXE\" >/dev/null 2>&1 &\n\
         rm -rf \"$STAGE\" || true\n"
    )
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
        .user_agent(concat!("BeyoundLarp/", env!("CARGO_PKG_VERSION")))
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

        let latest_version = tag.strip_prefix(TAG_PREFIX).unwrap_or(tag).to_owned();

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

pub fn apply_self_update(paths: &WorkspacePaths, info: &SelfUpdateInfo) -> Result<()> {
    let current_exe = platform::strip_verbatim_prefix(
        &std::env::current_exe().context("resolving current executable path")?,
    );
    let install_dir = current_exe
        .parent()
        .context("resolving installation directory")?;
    ensure!(
        !is_dev_build_dir(install_dir),
        "auto-update cannot overwrite a local development build ({})",
        install_dir.display()
    );

    let exe_name = current_exe
        .file_name()
        .context("resolving executable filename")?
        .to_string_lossy()
        .to_string();

    let archive_str = stage_self_update(paths, info)?;
    let archive_path = Path::new(&archive_str);
    let stage_root = archive_path
        .parent()
        .context("resolving self-update staging directory")?;
    let unpacked_dir = stage_root.join("unpacked");
    if unpacked_dir.exists() {
        fs::remove_dir_all(&unpacked_dir)?;
    }

    if info.asset_name.to_ascii_lowercase().ends_with(".zip") {
        extract_zip_safely(archive_path, &unpacked_dir)?;
    } else if info.asset_name.to_ascii_lowercase().ends_with(".tar.gz") {
        extract_tar_gz_safely(archive_path, &unpacked_dir)?;
    } else {
        bail!("unsupported self-update archive '{}'", info.asset_name);
    }

    ensure!(
        unpacked_dir.join(&exe_name).is_file(),
        "expected executable '{}' not found in extracted update package",
        exe_name
    );

    let pid = std::process::id();
    let helper_dir = paths.staging_dir().join("self-update");
    fs::create_dir_all(&helper_dir)?;

    #[cfg(windows)]
    {
        let script_path = helper_dir.join("apply-update.ps1");
        let script = build_windows_apply_script(pid, &unpacked_dir, install_dir, &exe_name, stage_root);
        fs::write(&script_path, script)
            .with_context(|| format!("writing {}", script_path.display()))?;

        let mut cmd = Command::new(platform::find_windows_powershell());
        cmd.args([
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-ExecutionPolicy",
            "Bypass",
            "-WindowStyle",
            "Hidden",
            "-File",
        ])
        .arg(&script_path)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null());
        platform::configure_child_window(&mut cmd, true);
        cmd.spawn().context("launching Windows self-update helper")?;
    }

    #[cfg(not(windows))]
    {
        use std::os::unix::fs::PermissionsExt;
        let script_path = helper_dir.join("apply-update.sh");
        let script = build_unix_apply_script(pid, &unpacked_dir, install_dir, &exe_name, stage_root);
        fs::write(&script_path, script)
            .with_context(|| format!("writing {}", script_path.display()))?;
        let mut perms = fs::metadata(&script_path)?.permissions();
        perms.set_mode(0o755);
        fs::set_permissions(&script_path, perms)?;

        Command::new("/bin/sh")
            .arg(&script_path)
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
            .context("launching Unix self-update helper")?;
    }

    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::{SystemTime, UNIX_EPOCH};
    use zip::write::SimpleFileOptions;
    use zip::ZipWriter;

    fn temp_dir(label: &str) -> PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let path = std::env::temp_dir().join(format!("beyound-larp-upd-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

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

    #[test]
    fn rejects_dev_build_install_dir() {
        assert!(is_dev_build_dir(Path::new(r"E:\LL\beyound-larp\src-tauri\target\debug")));
        assert!(is_dev_build_dir(Path::new("/home/u/LL/beyound-larp/src-tauri/target/release")));
        assert!(!is_dev_build_dir(Path::new(r"C:\Users\u\AppData\Local\BeyoundLarp\app")));
    }

    #[test]
    fn validates_archive_entry_paths_and_rejects_traversal() {
        assert_eq!(
            validate_archive_entry_path("./catalog/v2/index.json").unwrap(),
            PathBuf::from("catalog/v2/index.json")
        );
        assert!(validate_archive_entry_path("../evil.exe").is_err());
        assert!(validate_archive_entry_path("/etc/passwd").is_err());
        assert!(validate_archive_entry_path("a/../../b").is_err());
        assert!(validate_archive_entry_path("").is_err());
    }

    #[test]
    fn extracts_zip_safely_and_rejects_zipslip() {
        let root = temp_dir("zip");
        let good_zip = root.join("good.zip");
        {
            let f = File::create(&good_zip).expect("create good zip");
            let mut zw = ZipWriter::new(f);
            zw.start_file("beyound-larp.exe", SimpleFileOptions::default()).unwrap();
            zw.write_all(b"bin").unwrap();
            zw.finish().unwrap();
        }
        let dest = root.join("out");
        extract_zip_safely(&good_zip, &dest).expect("extract good zip");
        assert!(dest.join("beyound-larp.exe").is_file());

        let bad_zip = root.join("bad.zip");
        {
            let f = File::create(&bad_zip).expect("create bad zip");
            let mut zw = ZipWriter::new(f);
            zw.start_file("../escape.exe", SimpleFileOptions::default()).unwrap();
            zw.write_all(b"bad").unwrap();
            zw.finish().unwrap();
        }
        let err = extract_zip_safely(&bad_zip, &root.join("bad-out")).expect_err("must reject zipslip");
        assert!(err.to_string().contains("escapes"), "{err}");

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn builds_windows_and_unix_helper_scripts_with_escaped_paths() {
        let ps = build_windows_apply_script(
            4242,
            Path::new(r"\\?\C:\O'Brien\stage\unpacked"),
            Path::new(r"C:\O'Brien\app"),
            "beyound-larp.exe",
            Path::new(r"C:\O'Brien\stage"),
        );
        assert!(ps.contains("$pidToWait = 4242"));
        assert!(ps.contains("O''Brien"));
        assert!(!ps.contains(r"\\?\"));
        assert!(ps.contains("Start-Process -FilePath $exePath"));

        let sh = build_unix_apply_script(
            4242,
            Path::new("/tmp/it's/unpacked"),
            Path::new("/opt/it's/app"),
            "beyound-larp",
            Path::new("/tmp/it's/stage"),
        );
        assert!(sh.contains("PID=4242"));
        assert!(sh.contains(r"it'\''s"));
        assert!(sh.contains("chmod +x"));
    }
}
