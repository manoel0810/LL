use std::fs;
use std::path::{Path, PathBuf};

use anyhow::{Context, Result, bail};
use serde::Serialize;

use crate::catalog::RuntimeManifestV2;
use crate::platform;
use crate::workspace::{SaveMode, WorkspacePaths};

#[derive(Debug, Clone, Copy, Serialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum SaveLinkKind {
    VaultLinked,
    Isolated,
    FallbackIsolated,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ProvisionedEnvironment {
    pub runtime_id: String,
    pub root_dir: PathBuf,
    pub data_dir: PathBuf,
    pub title_dir: PathBuf,
    pub saves_dir: PathBuf,
    pub vault_saves_dir: PathBuf,
    pub config_dir: PathBuf,
    pub cache_dir: PathBuf,
    pub logs_dir: PathBuf,
    pub link_kind: SaveLinkKind,
}

pub fn provision_environment(
    paths: &WorkspacePaths,
    manifest: &RuntimeManifestV2,
    save_mode: SaveMode,
) -> Result<ProvisionedEnvironment> {
    provision_environment_for_profile(paths, manifest, save_mode, "default")
}

pub fn provision_environment_for_profile(
    paths: &WorkspacePaths,
    manifest: &RuntimeManifestV2,
    save_mode: SaveMode,
    active_profile: &str,
) -> Result<ProvisionedEnvironment> {
    let runtime_id = &manifest.id;
    let title_id = &manifest.isolation.title_id;

    let root_dir = paths.environment_dir(runtime_id);
    let data_dir = root_dir.join("data");
    let title_dir = data_dir.join(title_id);
    let saves_dir = title_dir.join("saves");
    let config_dir = root_dir.join("config");
    let cache_dir = root_dir.join("cache");
    let logs_dir = root_dir.join("logs");
    let vault_saves_dir = paths.vault_profile_saves_dir(title_id, active_profile);

    for dir in [&title_dir, &config_dir, &cache_dir, &logs_dir, &vault_saves_dir] {
        fs::create_dir_all(dir).with_context(|| format!("creating {}", dir.display()))?;
    }

    let link_kind = match save_mode {
        SaveMode::Isolated => ensure_isolated_saves(&saves_dir)?,
        SaveMode::Vault => ensure_vault_link(&saves_dir, &vault_saves_dir)?,
    };

    Ok(ProvisionedEnvironment {
        runtime_id: runtime_id.clone(),
        root_dir,
        data_dir,
        title_dir,
        saves_dir,
        vault_saves_dir,
        config_dir,
        cache_dir,
        logs_dir,
        link_kind,
    })
}

fn ensure_isolated_saves(saves_dir: &Path) -> Result<SaveLinkKind> {
    if platform::is_dir_link(saves_dir) {
        platform::remove_dir_link(saves_dir)?;
    }
    fs::create_dir_all(saves_dir)
        .with_context(|| format!("creating isolated saves dir {}", saves_dir.display()))?;
    Ok(SaveLinkKind::Isolated)
}

fn ensure_vault_link(saves_dir: &Path, vault_saves_dir: &Path) -> Result<SaveLinkKind> {
    if platform::is_dir_link(saves_dir) {
        if let Some(target) = platform::read_dir_link_target(saves_dir)
            && same_dir(&target, vault_saves_dir)
        {
            return Ok(SaveLinkKind::VaultLinked);
        }
        platform::remove_dir_link(saves_dir)?;
    } else if saves_dir.exists() {
        let local_has_files = dir_has_entries(saves_dir)?;
        let vault_has_files = dir_has_entries(vault_saves_dir)?;
        if local_has_files && vault_has_files {
            bail!(
                "both isolated saves ({}) and Save Vault ({}) contain files; refusing to overwrite either",
                saves_dir.display(),
                vault_saves_dir.display()
            );
        }
        if local_has_files {
            move_dir_contents(saves_dir, vault_saves_dir)?;
        }
        fs::remove_dir_all(saves_dir)
            .with_context(|| format!("clearing empty saves dir {}", saves_dir.display()))?;
    }

    match platform::create_dir_link(saves_dir, vault_saves_dir) {
        Ok(()) => Ok(SaveLinkKind::VaultLinked),
        Err(_) => {
            fs::create_dir_all(saves_dir)?;
            Ok(SaveLinkKind::FallbackIsolated)
        }
    }
}

fn dir_has_entries(dir: &Path) -> Result<bool> {
    if !dir.is_dir() {
        return Ok(false);
    }
    Ok(fs::read_dir(dir)?.next().is_some())
}

fn same_dir(a: &Path, b: &Path) -> bool {
    match (fs::canonicalize(a), fs::canonicalize(b)) {
        (Ok(ca), Ok(cb)) => ca == cb,
        _ => a == b,
    }
}

fn move_dir_contents(src: &Path, dst: &Path) -> Result<()> {
    fs::create_dir_all(dst)?;
    for entry in fs::read_dir(src)? {
        let entry = entry?;
        let target = dst.join(entry.file_name());
        if fs::rename(entry.path(), &target).is_err() {
            copy_recursive(&entry.path(), &target)?;
        }
    }
    Ok(())
}

fn copy_recursive(src: &Path, dst: &Path) -> Result<()> {
    if src.is_dir() {
        fs::create_dir_all(dst)?;
        for entry in fs::read_dir(src)? {
            let entry = entry?;
            copy_recursive(&entry.path(), &dst.join(entry.file_name()))?;
        }
    } else {
        fs::copy(src, dst)?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::{default_catalog_dir, load_catalog_from_dir};

    fn temp_dir(label: &str) -> PathBuf {
        let nanos = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let path = std::env::temp_dir().join(format!("beyound-larp-iso-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    fn cleanup(root: &Path, env_saves: &[&Path]) {
        for s in env_saves {
            if platform::is_dir_link(s) {
                let _ = platform::remove_dir_link(s);
            }
        }
        let _ = fs::remove_dir_all(root);
    }

    #[test]
    fn isolates_settings_per_runtime_while_sharing_save_vault() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).expect("catalog");
        let larpcity = &catalog.iter().find(|r| r.manifest.id == "larpcity").expect("larpcity").manifest;
        let vodka = &catalog.iter().find(|r| r.manifest.id == "vodka").expect("vodka").manifest;

        let root = temp_dir("shared");
        let paths = WorkspacePaths::from_root(root.clone());

        let env_lc = provision_environment(&paths, larpcity, SaveMode::Vault).expect("env larpcity");
        let env_vk = provision_environment(&paths, vodka, SaveMode::Vault).expect("env vodka");

        // settings.ini stays strictly isolated per runtime
        fs::write(env_lc.title_dir.join("settings.ini"), "preset=ultra\n").expect("write lc settings");
        fs::write(env_vk.title_dir.join("settings.ini"), "preset=high\n").expect("write vk settings");
        assert_ne!(
            fs::read_to_string(env_lc.title_dir.join("settings.ini")).expect("read lc"),
            fs::read_to_string(env_vk.title_dir.join("settings.ini")).expect("read vk"),
        );

        // Save Vault link works on NTFS / Unix
        if env_lc.link_kind == SaveLinkKind::VaultLinked && env_vk.link_kind == SaveLinkKind::VaultLinked {
            fs::write(env_lc.saves_dir.join("slot0.sav"), b"save-data").expect("write save via lc");
            assert_eq!(
                fs::read(env_vk.saves_dir.join("slot0.sav")).expect("read save via vk"),
                b"save-data"
            );

            // Switching one runtime to Isolated removes only the link; vault stays untouched
            let env_vk_iso =
                provision_environment(&paths, vodka, SaveMode::Isolated).expect("switch vodka isolated");
            assert_eq!(env_vk_iso.link_kind, SaveLinkKind::Isolated);
            assert!(env_lc.vault_saves_dir.join("slot0.sav").is_file());
            assert!(!env_vk_iso.saves_dir.join("slot0.sav").exists());
        }

        cleanup(&root, &[&env_lc.saves_dir, &env_vk.saves_dir]);
    }

    #[test]
    fn refuses_to_link_vault_when_both_sides_have_saves() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).expect("catalog");
        let larpcity = &catalog.iter().find(|r| r.manifest.id == "larpcity").expect("larpcity").manifest;

        let root = temp_dir("conflict");
        let paths = WorkspacePaths::from_root(root.clone());

        let env_iso = provision_environment(&paths, larpcity, SaveMode::Isolated).expect("iso");
        fs::write(env_iso.saves_dir.join("local.sav"), b"local").expect("local save");
        fs::write(env_iso.vault_saves_dir.join("vault.sav"), b"vault").expect("vault save");

        let err = provision_environment(&paths, larpcity, SaveMode::Vault)
            .expect_err("must refuse overwriting");
        assert!(err.to_string().contains("refusing to overwrite"), "{err}");
        assert!(env_iso.saves_dir.join("local.sav").is_file());
        assert!(env_iso.vault_saves_dir.join("vault.sav").is_file());

        cleanup(&root, &[&env_iso.saves_dir]);
    }
}
