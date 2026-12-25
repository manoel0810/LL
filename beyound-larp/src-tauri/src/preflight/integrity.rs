use std::fs::{self, File};
use std::io::Read;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{SystemTime, UNIX_EPOCH};

use anyhow::{Context, Result, ensure};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};

use crate::workspace::WorkspacePaths;

pub const REFERENCE_SOURCE_TAG: &str = "CYBERLEEK";
const BUFFER_SIZE: usize = 256 * 1024;
const REPORT_FILE: &str = "integrity-report.json";

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IntegrityManifest {
    pub schema_version: u32,
    #[serde(default)]
    pub generated_at_utc: Option<String>,
    pub source_folder_name: String,
    pub total_files: usize,
    pub total_size_bytes: u64,
    pub files: Vec<IntegrityManifestEntry>,
}

#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IntegrityManifestEntry {
    pub relative_path: String,
    #[serde(default)]
    pub name: Option<String>,
    #[serde(default)]
    pub extension: Option<String>,
    pub size_bytes: u64,
    pub sha256: String,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IntegrityManifestInfo {
    pub source_tag: String,
    pub source_folder_name: String,
    pub total_files: usize,
    pub total_size_bytes: u64,
    pub manifest_path: String,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum IntegrityMismatchKind {
    Missing,
    SizeMismatch,
    HashMismatch,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct IntegrityMismatch {
    pub relative_path: String,
    pub kind: IntegrityMismatchKind,
    pub expected_size: u64,
    pub actual_size: Option<u64>,
    pub expected_sha256: String,
    pub actual_sha256: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct IntegrityReport {
    pub reference_source: String,
    pub game_dir: String,
    pub checked_at_unix: u64,
    pub total_files: usize,
    pub ok_files: usize,
    pub mismatches: Vec<IntegrityMismatch>,
    pub passed: bool,
    pub cancelled: bool,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IntegrityProgress {
    pub active: bool,
    pub percent: f64,
    pub checked_files: usize,
    pub total_files: usize,
    pub current_file: String,
    pub bytes_checked: u64,
    pub total_bytes: u64,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IntegrityStatusDto {
    pub manifest: Option<IntegrityManifestInfo>,
    pub last_report: Option<IntegrityReport>,
    pub running: bool,
}

pub fn resolve_manifest_path(paths: &WorkspacePaths) -> Option<PathBuf> {
    let ws_candidate = paths.root.join("game-integrity-manifest.json");
    if ws_candidate.is_file() {
        return Some(ws_candidate);
    }
    if let Ok(exe) = std::env::current_exe()
        && let Some(exe_dir) = exe.parent()
    {
        let bundled = exe_dir.join("game-integrity-manifest.json");
        if bundled.is_file() {
            return Some(bundled);
        }
    }
    let repo_candidate = Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("..")
        .join("..")
        .join("game-integrity-manifest.json");
    if repo_candidate.is_file() {
        return Some(repo_candidate);
    }
    None
}

pub fn load_manifest(path: &Path) -> Result<IntegrityManifest> {
    let bytes = fs::read(path).with_context(|| format!("reading {}", path.display()))?;
    let manifest: IntegrityManifest =
        serde_json::from_slice(&bytes).with_context(|| format!("parsing {}", path.display()))?;
    ensure!(
        !manifest.files.is_empty(),
        "integrity manifest '{}' contains no files",
        path.display()
    );
    Ok(manifest)
}

pub fn manifest_info(path: &Path, manifest: &IntegrityManifest) -> IntegrityManifestInfo {
    IntegrityManifestInfo {
        source_tag: REFERENCE_SOURCE_TAG.to_owned(),
        source_folder_name: manifest.source_folder_name.clone(),
        total_files: manifest.files.len(),
        total_size_bytes: manifest.total_size_bytes,
        manifest_path: path.to_string_lossy().to_string(),
    }
}

pub fn load_last_report(paths: &WorkspacePaths) -> Option<IntegrityReport> {
    let file = paths.root.join(REPORT_FILE);
    let bytes = fs::read(&file).ok()?;
    serde_json::from_slice(&bytes).ok()
}

pub fn save_report(paths: &WorkspacePaths, report: &IntegrityReport) -> Result<()> {
    fs::create_dir_all(&paths.root)?;
    let file = paths.root.join(REPORT_FILE);
    let tmp = file.with_extension("json.tmp");
    let bytes = serde_json::to_vec_pretty(report)?;
    fs::write(&tmp, bytes)?;
    fs::rename(&tmp, &file)?;
    Ok(())
}

pub fn verify_game_integrity(
    game_dir: &Path,
    manifest: &IntegrityManifest,
    cancel: &AtomicBool,
    emit_progress: &(dyn Fn(IntegrityProgress) + Send + Sync),
) -> Result<IntegrityReport> {
    let total_files = manifest.files.len();
    let total_bytes: u64 = manifest
        .files
        .iter()
        .map(|f| f.size_bytes)
        .sum::<u64>()
        .max(1);
    let mut bytes_checked: u64 = 0;
    let mut ok_files: usize = 0;
    let mut mismatches: Vec<IntegrityMismatch> = Vec::new();
    let mut cancelled = false;
    let mut buffer = vec![0u8; BUFFER_SIZE];

    for (idx, entry) in manifest.files.iter().enumerate() {
        if cancel.load(Ordering::Relaxed) {
            cancelled = true;
            break;
        }

        let rel_native = entry.relative_path.replace(['/', '\\'], std::path::MAIN_SEPARATOR_STR);
        let full_path = game_dir.join(&rel_native);

        emit_progress(IntegrityProgress {
            active: true,
            percent: ((bytes_checked as f64 / total_bytes as f64) * 100.0).min(100.0),
            checked_files: idx,
            total_files,
            current_file: entry.relative_path.clone(),
            bytes_checked,
            total_bytes,
        });

        let meta = match fs::metadata(&full_path) {
            Ok(m) if m.is_file() => m,
            _ => {
                mismatches.push(IntegrityMismatch {
                    relative_path: entry.relative_path.clone(),
                    kind: IntegrityMismatchKind::Missing,
                    expected_size: entry.size_bytes,
                    actual_size: None,
                    expected_sha256: entry.sha256.clone(),
                    actual_sha256: None,
                });
                bytes_checked = bytes_checked.saturating_add(entry.size_bytes);
                continue;
            }
        };

        let actual_size = meta.len();
        if actual_size != entry.size_bytes {
            mismatches.push(IntegrityMismatch {
                relative_path: entry.relative_path.clone(),
                kind: IntegrityMismatchKind::SizeMismatch,
                expected_size: entry.size_bytes,
                actual_size: Some(actual_size),
                expected_sha256: entry.sha256.clone(),
                actual_sha256: None,
            });
            bytes_checked = bytes_checked.saturating_add(entry.size_bytes);
            continue;
        }

        let mut file = File::open(&full_path)
            .with_context(|| format!("opening {}", full_path.display()))?;
        let mut hasher = Sha256::new();
        let mut file_bytes_read: u64 = 0;

        loop {
            if cancel.load(Ordering::Relaxed) {
                cancelled = true;
                break;
            }
            let n = file.read(&mut buffer)?;
            if n == 0 {
                break;
            }
            hasher.update(&buffer[..n]);
            file_bytes_read = file_bytes_read.saturating_add(n as u64);
            bytes_checked = bytes_checked.saturating_add(n as u64);
            if file_bytes_read.is_multiple_of((BUFFER_SIZE as u64) * 8) {
                emit_progress(IntegrityProgress {
                    active: true,
                    percent: ((bytes_checked as f64 / total_bytes as f64) * 100.0).min(100.0),
                    checked_files: idx,
                    total_files,
                    current_file: entry.relative_path.clone(),
                    bytes_checked,
                    total_bytes,
                });
            }
        }

        if cancelled {
            break;
        }

        let actual_sha = format_hex(&hasher.finalize());
        if actual_sha.eq_ignore_ascii_case(&entry.sha256) {
            ok_files += 1;
        } else {
            mismatches.push(IntegrityMismatch {
                relative_path: entry.relative_path.clone(),
                kind: IntegrityMismatchKind::HashMismatch,
                expected_size: entry.size_bytes,
                actual_size: Some(actual_size),
                expected_sha256: entry.sha256.clone(),
                actual_sha256: Some(actual_sha),
            });
        }
    }

    let checked_at_unix = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0);

    emit_progress(IntegrityProgress {
        active: false,
        percent: if cancelled {
            ((bytes_checked as f64 / total_bytes as f64) * 100.0).min(100.0)
        } else {
            100.0
        },
        checked_files: if cancelled { ok_files + mismatches.len() } else { total_files },
        total_files,
        current_file: String::new(),
        bytes_checked,
        total_bytes,
    });

    Ok(IntegrityReport {
        reference_source: REFERENCE_SOURCE_TAG.to_owned(),
        game_dir: game_dir.to_string_lossy().to_string(),
        checked_at_unix,
        total_files,
        ok_files,
        passed: !cancelled && mismatches.is_empty(),
        mismatches,
        cancelled,
    })
}

fn format_hex(digest: &[u8]) -> String {
    let mut out = String::with_capacity(digest.len() * 2);
    for byte in digest {
        use std::fmt::Write;
        let _ = write!(&mut out, "{byte:02x}");
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::sha256_hex;
    use std::sync::Mutex;

    fn temp_dir(label: &str) -> PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let path = std::env::temp_dir().join(format!("beyound-larp-int-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn verifies_ok_missing_size_and_hash_mismatches_and_persists_report() {
        let ws_root = temp_dir("ws");
        let game = temp_dir("game");
        let paths = WorkspacePaths::from_root(ws_root.clone());

        let ok_bytes = b"good-file-content";
        let bad_hash_expected = b"expected-1";
        let bad_hash_actual = b"corrupte-1";
        let bad_size_expected = b"123456";
        let bad_size_actual = b"123";

        fs::write(game.join("ok.bin"), ok_bytes).expect("ok");
        fs::write(game.join("hash.bin"), bad_hash_actual).expect("hash");
        fs::write(game.join("size.bin"), bad_size_actual).expect("size");

        let manifest = IntegrityManifest {
            schema_version: 1,
            generated_at_utc: None,
            source_folder_name: "GTA6.Xbox.v1.0.2.1-CYBERLEEK".to_owned(),
            total_files: 4,
            total_size_bytes: (ok_bytes.len() + bad_hash_expected.len() + bad_size_expected.len() + 5) as u64,
            files: vec![
                IntegrityManifestEntry {
                    relative_path: "ok.bin".to_owned(),
                    name: None,
                    extension: None,
                    size_bytes: ok_bytes.len() as u64,
                    sha256: sha256_hex(ok_bytes),
                },
                IntegrityManifestEntry {
                    relative_path: "hash.bin".to_owned(),
                    name: None,
                    extension: None,
                    size_bytes: bad_hash_expected.len() as u64,
                    sha256: sha256_hex(bad_hash_expected),
                },
                IntegrityManifestEntry {
                    relative_path: "size.bin".to_owned(),
                    name: None,
                    extension: None,
                    size_bytes: bad_size_expected.len() as u64,
                    sha256: sha256_hex(bad_size_expected),
                },
                IntegrityManifestEntry {
                    relative_path: "missing.bin".to_owned(),
                    name: None,
                    extension: None,
                    size_bytes: 5,
                    sha256: "00".repeat(32),
                },
            ],
        };

        let last_pct = Mutex::new(0.0f64);
        let cancel = AtomicBool::new(false);
        let report = verify_game_integrity(&game, &manifest, &cancel, &|p| {
            *last_pct.lock().expect("lock") = p.percent;
        })
        .expect("verify");

        assert_eq!(report.reference_source, "CYBERLEEK");
        assert!(!report.passed);
        assert!(!report.cancelled);
        assert_eq!(report.ok_files, 1);
        assert_eq!(report.mismatches.len(), 3);
        assert_eq!(*last_pct.lock().expect("lock"), 100.0);

        save_report(&paths, &report).expect("save");
        let loaded = load_last_report(&paths).expect("load");
        assert_eq!(loaded.reference_source, "CYBERLEEK");
        assert_eq!(loaded.mismatches.len(), 3);

        let _ = fs::remove_dir_all(&ws_root);
        let _ = fs::remove_dir_all(&game);
    }

    #[test]
    fn cancels_immediately_when_cancel_flag_is_set() {
        let game = temp_dir("cancel");
        let manifest = IntegrityManifest {
            schema_version: 1,
            generated_at_utc: None,
            source_folder_name: "test".to_owned(),
            total_files: 1,
            total_size_bytes: 10,
            files: vec![IntegrityManifestEntry {
                relative_path: "a.bin".to_owned(),
                name: None,
                extension: None,
                size_bytes: 10,
                sha256: "00".repeat(32),
            }],
        };
        let cancel = AtomicBool::new(true);
        let report = verify_game_integrity(&game, &manifest, &cancel, &|_| {}).expect("cancel");
        assert!(report.cancelled);
        assert!(!report.passed);
        let _ = fs::remove_dir_all(&game);
    }
}
