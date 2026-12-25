use std::fs;
use std::path::{Path, PathBuf};

use anyhow::Result;
use serde::{Deserialize, Serialize};

use crate::catalog::LoadedRuntimeV2;
use crate::saves::{self, DEFAULT_TITLE_ID, SaveTreeSummary};
use crate::workspace::{
    LauncherSettings, LocalInstallation, WorkspacePaths, detect_runtime_in_folder,
    make_installation_id,
};

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LlV1DetectedInstall {
    pub runtime_id: String,
    pub display_name: String,
    pub root_path: String,
    pub detected_version: Option<String>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LlV1Preview {
    pub found: bool,
    pub workspace_root: String,
    pub game_dir: Option<String>,
    pub has_saves: bool,
    pub saves_summary: SaveTreeSummary,
    pub zip_backup_count: usize,
    pub detected_installations: Vec<LlV1DetectedInstall>,
}

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MigrationOptions {
    pub import_game_dir: bool,
    pub import_saves: bool,
    pub import_installations: bool,
    pub target_save_profile: String,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct MigrationResult {
    pub imported_game_dir: Option<String>,
    pub imported_saves_files: usize,
    pub imported_installations: usize,
    pub backup_id: Option<String>,
}

pub fn default_ll_v1_root() -> PathBuf {
    #[cfg(windows)]
    {
        if let Some(local) = std::env::var_os("LOCALAPPDATA") {
            return PathBuf::from(local).join("LL");
        }
    }
    #[cfg(not(windows))]
    {
        if let Some(home) = std::env::var_os("HOME") {
            return PathBuf::from(home).join(".local").join("share").join("LL");
        }
    }
    PathBuf::from("LL")
}

pub fn detect_ll_v1_workspace(custom_root: Option<&Path>, catalog: &[LoadedRuntimeV2]) -> LlV1Preview {
    let root = custom_root
        .map(Path::to_path_buf)
        .unwrap_or_else(default_ll_v1_root);
    if !root.is_dir() {
        return LlV1Preview {
            found: false,
            workspace_root: root.to_string_lossy().to_string(),
            game_dir: None,
            has_saves: false,
            saves_summary: SaveTreeSummary::default(),
            zip_backup_count: 0,
            detected_installations: Vec::new(),
        };
    }

    let game_dir = read_ll_v1_game_dir(&root.join("launcher-settings.json"));
    let saves_dir = root.join("data").join(DEFAULT_TITLE_ID).join("saves");
    let saves_summary = saves::inspect_save_tree(&saves_dir);
    let zip_backup_count = count_zip_backups(&root.join("backups").join("saves"));
    let detected_installations = discover_ll_v1_installations(&root, catalog);

    let found = game_dir.is_some()
        || saves_summary.file_count > 0
        || zip_backup_count > 0
        || !detected_installations.is_empty();

    LlV1Preview {
        found,
        workspace_root: root.to_string_lossy().to_string(),
        game_dir,
        has_saves: saves_summary.file_count > 0,
        saves_summary,
        zip_backup_count,
        detected_installations,
    }
}

pub fn execute_ll_v1_migration(
    ll_root: &Path,
    paths: &WorkspacePaths,
    settings: &mut LauncherSettings,
    catalog: &[LoadedRuntimeV2],
    options: &MigrationOptions,
) -> Result<MigrationResult> {
    let preview = detect_ll_v1_workspace(Some(ll_root), catalog);
    let mut imported_game_dir = None;
    let mut imported_saves_files = 0usize;
    let mut imported_installations = 0usize;
    let mut backup_id = None;

    if options.import_game_dir
        && let Some(dir) = preview.game_dir
    {
        settings.game_dir = Some(dir.clone());
        imported_game_dir = Some(dir);
    }

    if options.import_saves && preview.has_saves {
        let profile = saves::validate_profile_name(&options.target_save_profile)?;
        let src_saves = ll_root.join("data").join(DEFAULT_TITLE_ID).join("saves");
        let (summary, undo) = saves::import_saves_from_folder(
            &src_saves,
            paths,
            DEFAULT_TITLE_ID,
            &profile,
            "Migrated from LL v1",
        )?;
        imported_saves_files = summary.file_count;
        backup_id = undo;
    }

    if options.import_installations {
        for item in preview.detected_installations {
            let root_path = PathBuf::from(&item.root_path);
            let id = make_installation_id(&item.runtime_id, &root_path);
            let install = LocalInstallation {
                id: id.clone(),
                display_name: item.display_name,
                root_path: item.root_path,
                runtime_id: item.runtime_id,
                detected_version: item.detected_version,
                managed: false,
                channel_id: None,
            };
            settings.installations.retain(|i| i.id != id);
            settings.installations.push(install);
            if settings.active_installation_id.is_none() {
                settings.active_installation_id = Some(id);
            }
            imported_installations += 1;
        }
    }

    settings.ll_v1_migrated = true;
    settings.save(paths)?;

    Ok(MigrationResult {
        imported_game_dir,
        imported_saves_files,
        imported_installations,
        backup_id,
    })
}

fn read_ll_v1_game_dir(settings_file: &Path) -> Option<String> {
    let bytes = fs::read(settings_file).ok()?;
    let val: serde_json::Value = serde_json::from_slice(&bytes).ok()?;
    let exe_path = val
        .get("gameExecutablePath")
        .or_else(|| val.get("GameExecutablePath"))
        .and_then(serde_json::Value::as_str)
        .filter(|s| !s.trim().is_empty())?;
    let p = Path::new(exe_path);
    let dir = if p.is_file() || p.extension().is_some_and(|e| e.eq_ignore_ascii_case("exe")) {
        p.parent()?
    } else {
        p
    };
    dir.is_dir().then(|| dir.to_string_lossy().to_string())
}

fn count_zip_backups(dir: &Path) -> usize {
    let Ok(entries) = fs::read_dir(dir) else {
        return 0;
    };
    entries
        .filter_map(Result::ok)
        .filter(|e| {
            e.path()
                .extension()
                .and_then(|ext| ext.to_str())
                .is_some_and(|ext| ext.eq_ignore_ascii_case("zip"))
        })
        .count()
}

fn discover_ll_v1_installations(ll_root: &Path, catalog: &[LoadedRuntimeV2]) -> Vec<LlV1DetectedInstall> {
    let mut folders: Vec<PathBuf> = Vec::new();

    if let Ok(bytes) = fs::read(ll_root.join("external-runtimes.json"))
        && let Ok(val) = serde_json::from_slice::<serde_json::Value>(&bytes)
        && let Some(arr) = val.as_array()
    {
        for item in arr {
            if let Some(p) = item
                .get("rootPath")
                .or_else(|| item.get("RootPath"))
                .and_then(serde_json::Value::as_str)
            {
                folders.push(PathBuf::from(p));
            }
        }
    }

    let managed_legacy = ll_root.join("runtimes").join("larp");
    if let Ok(entries) = fs::read_dir(&managed_legacy) {
        for e in entries.filter_map(Result::ok) {
            if e.path().is_dir() {
                folders.push(e.path());
            }
        }
    }

    let mut out = Vec::new();
    for folder in folders {
        if !folder.is_dir() {
            continue;
        }
        let Some(det) = detect_runtime_in_folder(&folder, catalog) else {
            continue;
        };
        let short = catalog
            .iter()
            .find(|r| r.manifest.id == det.runtime_id)
            .map(|r| r.manifest.short_name.clone())
            .unwrap_or_else(|| det.runtime_id.clone());
        let display_name = match &det.detected_version {
            Some(v) => format!("{short} {v} (LL v1)"),
            None => format!("{short} (LL v1)"),
        };
        out.push(LlV1DetectedInstall {
            runtime_id: det.runtime_id,
            display_name,
            root_path: folder.to_string_lossy().to_string(),
            detected_version: det.detected_version,
        });
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::{default_catalog_dir, load_catalog_from_dir};

    fn temp_dir(label: &str) -> PathBuf {
        let nanos = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap()
            .as_nanos();
        let path = std::env::temp_dir().join(format!("bl-mig-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn detects_and_migrates_ll_v1_workspace_non_destructively() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).unwrap();
        let ll_v1 = temp_dir("ll-v1");
        let new_ws = temp_dir("new-ws");
        let game = temp_dir("game");
        let ext_vodka = temp_dir("ext-vodka-v0.9.2");

        fs::write(game.join("Title.exe"), b"").unwrap();
        fs::write(ext_vodka.join("vodka-launcher.exe"), b"").unwrap();
        fs::write(
            ll_v1.join("launcher-settings.json"),
            serde_json::json!({ "gameExecutablePath": game.join("Title.exe") }).to_string(),
        )
        .unwrap();
        fs::write(
            ll_v1.join("external-runtimes.json"),
            serde_json::json!([{ "rootPath": ext_vodka }]).to_string(),
        )
        .unwrap();

        let v1_saves = ll_v1.join("data").join(DEFAULT_TITLE_ID).join("saves").join("slot0");
        fs::create_dir_all(&v1_saves).unwrap();
        fs::write(v1_saves.join("save.dat"), b"ll-v1-save").unwrap();

        let backups = ll_v1.join("backups").join("saves");
        fs::create_dir_all(&backups).unwrap();
        fs::write(backups.join("backup1.zip"), b"zip").unwrap();

        let preview = detect_ll_v1_workspace(Some(&ll_v1), &catalog);
        assert!(preview.found);
        assert!(preview.has_saves);
        assert_eq!(preview.zip_backup_count, 1);
        assert_eq!(preview.detected_installations.len(), 1);
        assert_eq!(preview.detected_installations[0].runtime_id, "vodka");

        let paths = WorkspacePaths::from_root(new_ws.clone());
        let mut settings = LauncherSettings::default();
        let res = execute_ll_v1_migration(
            &ll_v1,
            &paths,
            &mut settings,
            &catalog,
            &MigrationOptions {
                import_game_dir: true,
                import_saves: true,
                import_installations: true,
                target_save_profile: "default".to_owned(),
            },
        )
        .unwrap();

        assert!(res.imported_game_dir.is_some());
        assert_eq!(res.imported_saves_files, 1);
        assert_eq!(res.imported_installations, 1);
        assert!(settings.ll_v1_migrated);

        // Save arrived in Save Vault AND original LL v1 folder stays intact
        assert_eq!(
            fs::read(paths.vault_profile_saves_dir(DEFAULT_TITLE_ID, "default").join("slot0").join("save.dat")).unwrap(),
            b"ll-v1-save"
        );
        assert!(v1_saves.join("save.dat").is_file());

        let _ = fs::remove_dir_all(&ll_v1);
        let _ = fs::remove_dir_all(&new_ws);
        let _ = fs::remove_dir_all(&game);
        let _ = fs::remove_dir_all(&ext_vodka);
    }
}
