use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};
use std::time::{SystemTime, UNIX_EPOCH};

use anyhow::{Context, Result, bail, ensure};
use regex::Regex;
use serde::{Deserialize, Serialize};

use crate::workspace::{LocalInstallation, WorkspacePaths};

pub const DEFAULT_TITLE_ID: &str = "7952987A";
const BACKUP_PREFIX: &str = "saves-backup-v1-";
const BACKUP_RECORD_FILE: &str = "backup.json";

#[derive(Debug, Clone, Default, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct SaveTreeSummary {
    pub exists: bool,
    pub file_count: usize,
    pub slot_count: usize,
    pub total_bytes: u64,
    pub newest_unix: Option<u64>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SaveProfileInfo {
    pub name: String,
    pub active: bool,
    pub summary: SaveTreeSummary,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct BackupRecord {
    id: String,
    reason: String,
    profile: String,
    file_count: usize,
    slot_count: usize,
    total_bytes: u64,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SaveBackupInfo {
    pub id: String,
    pub created_unix: u64,
    pub reason: String,
    pub profile: String,
    pub file_count: usize,
    pub slot_count: usize,
    pub total_bytes: u64,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RestoreOutcome {
    pub restored_id: String,
    pub undo_backup_id: Option<String>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ExternalSaveSource {
    pub id: String,
    pub label: String,
    pub path: String,
    pub summary: SaveTreeSummary,
    pub writable: bool,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SaveVaultOverview {
    pub title_id: String,
    pub active_profile: String,
    pub active_summary: SaveTreeSummary,
    pub profiles: Vec<SaveProfileInfo>,
    pub backups: Vec<SaveBackupInfo>,
    pub external_sources: Vec<ExternalSaveSource>,
}

pub fn validate_profile_name(raw: &str) -> Result<String> {
    let trimmed = raw.trim();
    let re = Regex::new(r"^[a-zA-Z0-9_-]{1,32}$").expect("valid profile regex");
    ensure!(
        re.is_match(trimmed),
        "profile name must contain 1-32 characters (letters, digits, '_' or '-')"
    );
    Ok(trimmed.to_owned())
}

pub fn inspect_save_tree(dir: &Path) -> SaveTreeSummary {
    if !dir.is_dir() {
        return SaveTreeSummary::default();
    }

    let mut file_count = 0usize;
    let mut total_bytes = 0u64;
    let mut newest_unix: Option<u64> = None;
    let mut slot_count = 0usize;

    if let Ok(top) = fs::read_dir(dir) {
        for entry in top.filter_map(Result::ok) {
            let name = entry.file_name().to_string_lossy().to_string();
            if name.starts_with('.') {
                continue;
            }
            // Treat top-level non-empty folders/files as readable save containers/slots
            // while remaining tolerant to future container format changes.
            let p = entry.path();
            if p.is_dir() || p.is_file() {
                slot_count += 1;
            }
            walk_stats(&p, &mut file_count, &mut total_bytes, &mut newest_unix);
        }
    }

    SaveTreeSummary {
        exists: true,
        file_count,
        slot_count: if file_count == 0 { 0 } else { slot_count },
        total_bytes,
        newest_unix,
    }
}

fn walk_stats(path: &Path, files: &mut usize, bytes: &mut u64, newest: &mut Option<u64>) {
    let Ok(meta) = fs::symlink_metadata(path) else {
        return;
    };
    if meta.is_symlink() {
        return;
    }
    if meta.is_file() {
        *files += 1;
        *bytes = bytes.saturating_add(meta.len());
        if let Ok(modified) = meta.modified()
            && let Ok(dur) = modified.duration_since(UNIX_EPOCH)
        {
            let secs = dur.as_secs();
            *newest = Some(newest.map_or(secs, |cur| cur.max(secs)));
        }
    } else if meta.is_dir()
        && let Ok(entries) = fs::read_dir(path)
    {
        for entry in entries.filter_map(Result::ok) {
            walk_stats(&entry.path(), files, bytes, newest);
        }
    }
}

pub fn list_profiles(paths: &WorkspacePaths, title_id: &str, active_profile: &str) -> Vec<SaveProfileInfo> {
    let profiles_dir = paths.vault_profiles_dir(title_id);
    let _ = fs::create_dir_all(paths.vault_profile_saves_dir(title_id, "default"));
    let _ = fs::create_dir_all(paths.vault_profile_saves_dir(title_id, active_profile));

    let mut names = Vec::new();
    if let Ok(entries) = fs::read_dir(&profiles_dir) {
        for entry in entries.filter_map(Result::ok) {
            let path = entry.path();
            if !path.is_dir() {
                continue;
            }
            let name = entry.file_name().to_string_lossy().to_string();
            if !name.starts_with('.') {
                names.push(name);
            }
        }
    }
    names.sort_by(|a, b| {
        (a != "default")
            .cmp(&(b != "default"))
            .then_with(|| a.to_ascii_lowercase().cmp(&b.to_ascii_lowercase()))
    });

    names
        .into_iter()
        .map(|name| {
            let summary = inspect_save_tree(&paths.vault_profile_saves_dir(title_id, &name));
            SaveProfileInfo {
                active: name == active_profile,
                name,
                summary,
            }
        })
        .collect()
}

pub fn create_profile(paths: &WorkspacePaths, title_id: &str, name: &str) -> Result<String> {
    let valid = validate_profile_name(name)?;
    let saves_dir = paths.vault_profile_saves_dir(title_id, &valid);
    ensure!(!saves_dir.exists(), "save profile '{valid}' already exists");
    fs::create_dir_all(&saves_dir)
        .with_context(|| format!("creating save profile directory {}", saves_dir.display()))?;
    Ok(valid)
}

pub fn delete_profile(
    paths: &WorkspacePaths,
    title_id: &str,
    active_profile: &str,
    name: &str,
) -> Result<()> {
    let valid = validate_profile_name(name)?;
    ensure!(valid != "default", "cannot delete the default save profile");
    ensure!(valid != active_profile, "cannot delete the active save profile");
    let dir = paths.vault_profiles_dir(title_id).join(&valid);
    ensure!(dir.is_dir(), "save profile '{valid}' does not exist");
    fs::remove_dir_all(&dir)?;
    Ok(())
}

pub fn create_backup(
    paths: &WorkspacePaths,
    title_id: &str,
    profile: &str,
    reason: &str,
) -> Result<Option<SaveBackupInfo>> {
    let active_saves = paths.vault_profile_saves_dir(title_id, profile);
    let summary = inspect_save_tree(&active_saves);
    if summary.file_count == 0 {
        return Ok(None);
    }

    let backups_dir = paths.vault_backups_dir(title_id);
    fs::create_dir_all(&backups_dir)?;

    let nanos = unique_nanos();
    let id = format!("{BACKUP_PREFIX}{nanos}");
    let target = backups_dir.join(&id);
    let staging = backups_dir.join(format!(".tmp-{nanos}"));

    ensure!(!target.exists(), "backup id collision: {id}");
    fs::create_dir_all(&staging)?;

    let staged_saves = staging.join("saves");
    if let Err(err) = copy_tree(&active_saves, &staged_saves) {
        let _ = fs::remove_dir_all(&staging);
        return Err(err).context("copying saves into backup staging");
    }

    let record = BackupRecord {
        id: id.clone(),
        reason: reason.to_owned(),
        profile: profile.to_owned(),
        file_count: summary.file_count,
        slot_count: summary.slot_count,
        total_bytes: summary.total_bytes,
    };
    let record_bytes = serde_json::to_vec_pretty(&record)?;
    if let Err(err) = fs::write(staging.join(BACKUP_RECORD_FILE), record_bytes) {
        let _ = fs::remove_dir_all(&staging);
        return Err(err).context("writing backup.json");
    }

    fs::rename(&staging, &target).with_context(|| {
        let _ = fs::remove_dir_all(&staging);
        format!("promoting backup {} -> {}", staging.display(), target.display())
    })?;

    Ok(Some(SaveBackupInfo {
        id,
        created_unix: (nanos / 1_000_000_000) as u64,
        reason: record.reason,
        profile: record.profile,
        file_count: record.file_count,
        slot_count: record.slot_count,
        total_bytes: record.total_bytes,
    }))
}

pub fn list_backups(paths: &WorkspacePaths, title_id: &str) -> Vec<SaveBackupInfo> {
    let backups_dir = paths.vault_backups_dir(title_id);
    if !backups_dir.is_dir() {
        return Vec::new();
    }

    let mut out = Vec::new();
    if let Ok(entries) = fs::read_dir(&backups_dir) {
        for entry in entries.filter_map(Result::ok) {
            let id = entry.file_name().to_string_lossy().to_string();
            let Some(nanos) = parse_backup_nanos(&id) else {
                continue;
            };
            let root = entry.path();
            if !root.is_dir() || !root.join("saves").is_dir() {
                continue;
            }
            let Ok(bytes) = fs::read(root.join(BACKUP_RECORD_FILE)) else {
                continue;
            };
            let Ok(rec) = serde_json::from_slice::<BackupRecord>(&bytes) else {
                continue;
            };
            if rec.id != id {
                continue;
            }
            out.push(SaveBackupInfo {
                id,
                created_unix: (nanos / 1_000_000_000) as u64,
                reason: rec.reason,
                profile: rec.profile,
                file_count: rec.file_count,
                slot_count: rec.slot_count,
                total_bytes: rec.total_bytes,
            });
        }
    }

    out.sort_by_key(|a| std::cmp::Reverse(parse_backup_nanos(&a.id)));
    out
}

pub fn restore_backup(
    paths: &WorkspacePaths,
    title_id: &str,
    profile: &str,
    backup_id: &str,
) -> Result<RestoreOutcome> {
    ensure!(
        parse_backup_nanos(backup_id).is_some(),
        "invalid save backup id '{backup_id}'"
    );
    let backup_saves = paths.vault_backups_dir(title_id).join(backup_id).join("saves");
    ensure!(
        backup_saves.is_dir(),
        "backup '{backup_id}' is missing or incomplete"
    );

    let outcome = replace_profile_saves_atomically(
        paths,
        title_id,
        profile,
        &backup_saves,
        "Before restore",
    )?;

    Ok(RestoreOutcome {
        restored_id: backup_id.to_owned(),
        undo_backup_id: outcome,
    })
}

pub fn import_saves_from_folder(
    source_dir: &Path,
    paths: &WorkspacePaths,
    title_id: &str,
    profile: &str,
    reason: &str,
) -> Result<(SaveTreeSummary, Option<String>)> {
    ensure!(
        source_dir.is_dir(),
        "source saves directory '{}' does not exist",
        source_dir.display()
    );
    let src_summary = inspect_save_tree(source_dir);
    ensure!(src_summary.file_count > 0, "no save files found in '{}'", source_dir.display());

    let undo_backup_id =
        replace_profile_saves_atomically(paths, title_id, profile, source_dir, reason)?;
    Ok((src_summary, undo_backup_id))
}

fn replace_profile_saves_atomically(
    paths: &WorkspacePaths,
    title_id: &str,
    profile: &str,
    source_saves: &Path,
    backup_reason: &str,
) -> Result<Option<String>> {
    let profile_dir = paths.vault_profiles_dir(title_id).join(profile);
    let active_saves = profile_dir.join("saves");
    fs::create_dir_all(&profile_dir)?;

    // 1. Stage replacement on the same volume before touching active saves.
    let nanos = unique_nanos();
    let staging = profile_dir.join(format!(".restore-staging-{nanos}"));
    if let Err(err) = copy_tree(source_saves, &staging) {
        let _ = fs::remove_dir_all(&staging);
        return Err(err).context("staging replacement saves");
    }

    // 2. Snapshot current active saves as an immutable backup (if non-empty).
    let undo_backup = create_backup(paths, title_id, profile, backup_reason)?;
    let undo_backup_id = undo_backup.as_ref().map(|b| b.id.clone());

    // 3. Swap out the previous folder and rename staging into place; rollback on error.
    let prev_holding = profile_dir.join(format!(".prev-{nanos}"));
    let had_active = active_saves.exists();
    if had_active
        && let Err(err) = fs::rename(&active_saves, &prev_holding)
    {
        let _ = fs::remove_dir_all(&staging);
        return Err(err).context("moving current saves aside for swap");
    }

    if let Err(swap_err) = fs::rename(&staging, &active_saves) {
        if had_active {
            let _ = fs::rename(&prev_holding, &active_saves);
        }
        let _ = fs::remove_dir_all(&staging);
        bail!("failed to promote restored saves: {swap_err}");
    }

    if had_active {
        let _ = fs::remove_dir_all(&prev_holding);
    }

    Ok(undo_backup_id)
}

pub fn discover_external_save_sources(
    paths: &WorkspacePaths,
    title_id: &str,
    installations: &[LocalInstallation],
) -> Vec<ExternalSaveSource> {
    let mut candidates: Vec<(String, String, PathBuf)> = Vec::new();

    #[cfg(windows)]
    {
        if let Some(local) = std::env::var_os("LOCALAPPDATA") {
            let local_p = PathBuf::from(local);
            candidates.push((
                "ll-v1".to_owned(),
                "LL v1 (Larp Launcher)".to_owned(),
                local_p.join("LL").join("data").join(title_id).join("saves"),
            ));
            candidates.push((
                "vodka-local".to_owned(),
                "VODKA Launcher".to_owned(),
                local_p.join("VODKA").join("data").join(title_id).join("saves"),
            ));
        }
        if let Some(roaming) = std::env::var_os("APPDATA") {
            candidates.push((
                "larpcity-roaming".to_owned(),
                "LarpCity".to_owned(),
                PathBuf::from(roaming)
                    .join("LarpCity")
                    .join("data")
                    .join(title_id)
                    .join("saves"),
            ));
        }
    }
    #[cfg(not(windows))]
    {
        if let Some(home) = std::env::var_os("HOME") {
            let h = PathBuf::from(home);
            candidates.push((
                "ll-v1".to_owned(),
                "LL v1 (Larp Launcher)".to_owned(),
                h.join(".local")
                    .join("share")
                    .join("LL")
                    .join("data")
                    .join(title_id)
                    .join("saves"),
            ));
        }
    }

    for inst in installations {
        candidates.push((
            format!("inst-{}", inst.id),
            inst.display_name.clone(),
            Path::new(&inst.root_path).join("data").join(title_id).join("saves"),
        ));
    }

    let vault_root = fs::canonicalize(paths.vault_dir()).ok();
    let mut found = Vec::new();
    for (id, label, path) in candidates {
        if !path.is_dir() {
            continue;
        }
        if let (Some(v), Ok(c)) = (&vault_root, fs::canonicalize(&path))
            && c.starts_with(v)
        {
            continue;
        }
        let summary = inspect_save_tree(&path);
        if summary.file_count == 0 {
            continue;
        }
        found.push(ExternalSaveSource {
            id,
            label,
            path: path.to_string_lossy().to_string(),
            summary,
            writable: test_dir_writable(&path),
        });
    }

    found
}

pub fn get_overview(
    paths: &WorkspacePaths,
    title_id: &str,
    active_profile: &str,
    installations: &[LocalInstallation],
) -> SaveVaultOverview {
    let active_summary = inspect_save_tree(&paths.vault_profile_saves_dir(title_id, active_profile));
    SaveVaultOverview {
        title_id: title_id.to_owned(),
        active_profile: active_profile.to_owned(),
        active_summary,
        profiles: list_profiles(paths, title_id, active_profile),
        backups: list_backups(paths, title_id),
        external_sources: discover_external_save_sources(paths, title_id, installations),
    }
}

fn parse_backup_nanos(id: &str) -> Option<u128> {
    let tail = id.strip_prefix(BACKUP_PREFIX)?;
    if tail.is_empty() || !tail.chars().all(|c| c.is_ascii_digit()) {
        return None;
    }
    tail.parse::<u128>().ok()
}

fn test_dir_writable(dir: &Path) -> bool {
    let probe = dir.join(format!(".bl-write-test-{}", unique_nanos()));
    let ok = File::create(&probe)
        .and_then(|mut f| {
            f.write_all(b"ok")?;
            f.flush()
        })
        .is_ok();
    let _ = fs::remove_file(&probe);
    ok
}

pub(crate) fn copy_tree(src: &Path, dst: &Path) -> Result<()> {
    fs::create_dir_all(dst)?;
    for entry in fs::read_dir(src)? {
        let entry = entry?;
        let name = entry.file_name();
        if name.to_string_lossy().starts_with(".bl-write-test-") {
            continue;
        }
        let s = entry.path();
        let meta = fs::symlink_metadata(&s)?;
        if meta.is_symlink() {
            continue;
        }
        let d = dst.join(name);
        if meta.is_dir() {
            copy_tree(&s, &d)?;
        } else if meta.is_file() {
            fs::copy(&s, &d)?;
        }
    }
    Ok(())
}

fn unique_nanos() -> u128 {
    static SEQ: std::sync::atomic::AtomicU64 = std::sync::atomic::AtomicU64::new(0);
    let now = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_nanos())
        .unwrap_or(0);
    let bump = SEQ.fetch_add(1, std::sync::atomic::Ordering::Relaxed) as u128;
    now.saturating_add(bump)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(label: &str) -> PathBuf {
        let path = std::env::temp_dir().join(format!("bl-saves-{label}-{}", unique_nanos()));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn backup_restore_and_undo_preserve_every_save_atomically() {
        let root = temp_dir("backup-undo");
        let paths = WorkspacePaths::from_root(root.clone());
        let saves_dir = paths.vault_profile_saves_dir(DEFAULT_TITLE_ID, "default");
        fs::create_dir_all(saves_dir.join("slot0")).unwrap();
        fs::write(saves_dir.join("slot0").join("save.dat"), b"v1").unwrap();

        let b1 = create_backup(&paths, DEFAULT_TITLE_ID, "default", "Manual")
            .unwrap()
            .expect("backup created");
        assert_eq!(b1.file_count, 1);
        assert_eq!(b1.slot_count, 1);

        // Overwrite save with v2
        fs::write(saves_dir.join("slot0").join("save.dat"), b"v2").unwrap();

        // Restore b1 -> automatically snapshots v2 as undo_backup_id
        let restored = restore_backup(&paths, DEFAULT_TITLE_ID, "default", &b1.id).unwrap();
        assert_eq!(fs::read(saves_dir.join("slot0").join("save.dat")).unwrap(), b"v1");
        let undo_id = restored.undo_backup_id.expect("undo backup must exist");

        // Undo restore -> v2 is back
        restore_backup(&paths, DEFAULT_TITLE_ID, "default", &undo_id).unwrap();
        assert_eq!(fs::read(saves_dir.join("slot0").join("save.dat")).unwrap(), b"v2");

        // Backups are never deleted
        assert!(list_backups(&paths, DEFAULT_TITLE_ID).len() >= 2);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn profiles_create_list_delete_rules_and_reject_traversal() {
        let root = temp_dir("profiles");
        let paths = WorkspacePaths::from_root(root.clone());

        let created = create_profile(&paths, DEFAULT_TITLE_ID, "neo-tests").unwrap();
        assert_eq!(created, "neo-tests");
        assert!(delete_profile(&paths, DEFAULT_TITLE_ID, "default", "default").is_err());
        assert!(delete_profile(&paths, DEFAULT_TITLE_ID, "neo-tests", "neo-tests").is_err());
        assert!(restore_backup(&paths, DEFAULT_TITLE_ID, "default", "../evil").is_err());

        delete_profile(&paths, DEFAULT_TITLE_ID, "default", "neo-tests").unwrap();
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn imports_external_saves_non_destructively_with_pre_backup() {
        let root = temp_dir("import");
        let src = temp_dir("ext-src");
        let paths = WorkspacePaths::from_root(root.clone());

        let active = paths.vault_profile_saves_dir(DEFAULT_TITLE_ID, "default");
        fs::create_dir_all(&active).unwrap();
        fs::write(active.join("old.sav"), b"old").unwrap();
        fs::write(src.join("new.sav"), b"new").unwrap();

        let (summary, undo) =
            import_saves_from_folder(&src, &paths, DEFAULT_TITLE_ID, "default", "Import test")
                .unwrap();
        assert_eq!(summary.file_count, 1);
        assert!(undo.is_some());
        assert!(active.join("new.sav").is_file());
        // Source folder stays completely untouched
        assert!(src.join("new.sav").is_file());

        let _ = fs::remove_dir_all(&root);
        let _ = fs::remove_dir_all(&src);
    }
}
