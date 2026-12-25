use std::collections::HashSet;
use std::fs::{self, File};
use std::io::{Read, Write};
use std::path::Path;
use std::process::Command;

use anyhow::{Context, Result, bail, ensure};
use serde::Serialize;
use sha2::{Digest, Sha256};
use zip::ZipArchive;

use crate::catalog::{RuntimeManifestV2, sha256_hex};
use crate::platform;

const MAX_DOWNLOAD_BYTES: u64 = 512 * 1024 * 1024;
const MAX_MEMBER_BYTES: u64 = 192 * 1024 * 1024;

#[derive(Debug, Clone)]
pub struct DepPackageSpec {
    pub id: &'static str,
    pub title: &'static str,
    pub detail: &'static str,
    pub folder: &'static str,
    pub members: &'static [DepMemberStatic],
}

#[derive(Debug)]
pub struct DepMemberStatic {
    pub file_name: &'static str,
    pub archive_path: Option<&'static str>,
    pub sha256: Option<&'static str>,
}

const KNOWN_PACKAGES: &[DepPackageSpec] = &[
    DepPackageSpec {
        id: "d3d12-agility-1.620.2",
        title: "Direct3D 12 Agility SDK 1.620.2",
        detail: "Microsoft Direct3D 12 runtime.",
        folder: "D3D12",
        members: &[
            DepMemberStatic {
                file_name: "D3D12Core.dll",
                archive_path: Some("build/native/bin/x64/D3D12Core.dll"),
                sha256: Some("70a6d47d335b4a15180544c01a35b84474522a369dc582d85fe057313a3aeaa0"),
            },
            DepMemberStatic {
                file_name: "LICENSE.txt",
                archive_path: Some("LICENSE.txt"),
                sha256: Some("c30b054818f141f016901bbb6260069bed3bdb0ee30bbad52f389258ec1a50af"),
            },
        ],
    },
    DepPackageSpec {
        id: "sdl3-3.4.20",
        title: "SDL3 3.4.20",
        detail: "Window and controller support.",
        folder: "",
        members: &[
            DepMemberStatic {
                file_name: "SDL3.dll",
                archive_path: Some("SDL3.dll"),
                sha256: Some("66844f10251cc1c10619ed5d8e4e3224f564900ee6d69ba87d63de782addae40"),
            },
            DepMemberStatic {
                file_name: "sdl3-license.txt",
                archive_path: Some("LICENSE.txt"),
                sha256: Some("1c040b8271b37e5076359f8fd54240e371114112924d2df81ef87c7d6a1dfdfd"),
            },
        ],
    },
    DepPackageSpec {
        id: "dlss-310.9.16",
        title: "NVIDIA DLSS 310.9.16",
        detail: "DLSS upscaling for GeForce RTX.",
        folder: "dlss",
        members: &[DepMemberStatic {
            file_name: "nvngx_dlss.dll",
            archive_path: None,
            sha256: Some("d00b5b0ab29c3ca101b70c3a5ecb3a01b7ef33766a3383a28a18623083e6123e"),
        }],
    },
    DepPackageSpec {
        id: "dlss-rr-310.9.16",
        title: "NVIDIA DLSS Ray Reconstruction 310.9.16",
        detail: "Reduces reflection and lighting noise on RTX cards.",
        folder: "dlss",
        members: &[DepMemberStatic {
            file_name: "nvngx_dlssd.dll",
            archive_path: None,
            sha256: Some("b49435ae346f227feafe7bbe937d88277ea0ee7323975ec06488f377fdb46cee"),
        }],
    },
    DepPackageSpec {
        id: "dlss-latewarp-310.7",
        title: "NVIDIA Reflex 2 Frame Warp 310.7",
        detail: "Optional input-latency reduction for RTX cards.",
        folder: "dlss",
        members: &[DepMemberStatic {
            file_name: "nvngx_latewarp.dll",
            archive_path: None,
            sha256: Some("4cd075c1602458f731480db39c8c84965fb15c36e77c5ecc3304a6c199a893d2"),
        }],
    },
    DepPackageSpec {
        id: "fsr-dx12",
        title: "AMD FidelityFX FSR DX12",
        detail: "Offline/bundled AMD upscaling runtime loader.",
        folder: "fsr",
        members: &[DepMemberStatic {
            file_name: "amd_fidelityfx_loader_dx12.dll",
            archive_path: None,
            sha256: None,
        }],
    },
];

fn download_url_for(id: &str) -> Option<(&'static str, bool)> {
    match id {
        "d3d12-agility-1.620.2" => Some((
            "https://api.nuget.org/v3-flatcontainer/microsoft.direct3d.d3d12/1.620.2/microsoft.direct3d.d3d12.1.620.2.nupkg",
            true,
        )),
        "sdl3-3.4.20" => Some((
            "https://github.com/libsdl-org/SDL/releases/download/release-3.4.20/SDL3-3.4.20-win32-x64.zip",
            true,
        )),
        "dlss-310.9.16" => Some((
            "https://github.com/NVIDIA/DLSS/raw/9981c6350dc58c0ce21f024fd65e31e851c31689/lib/Windows_x86_64/rel/nvngx_dlss.dll",
            false,
        )),
        "dlss-rr-310.9.16" => Some((
            "https://github.com/NVIDIA/DLSS/raw/9981c6350dc58c0ce21f024fd65e31e851c31689/lib/Windows_x86_64/rel/nvngx_dlssd.dll",
            false,
        )),
        "dlss-latewarp-310.7" => Some((
            "https://github.com/skuza-oss/vodka-runtimes/releases/download/latewarp-310.7/nvngx_latewarp.dll",
            false,
        )),
        _ => None,
    }
}

#[derive(Debug, Clone, Copy, Serialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum DependencyStatus {
    Verified,
    NeedsRepair,
    Missing,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DependencyInfo {
    pub id: String,
    pub title: String,
    pub detail: String,
    pub status: DependencyStatus,
    pub recommended: bool,
    pub downloadable: bool,
    pub missing_files: Vec<String>,
    pub mismatched_files: Vec<String>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DependencyProgress {
    pub id: String,
    pub bytes: u64,
    pub total: Option<u64>,
    pub message: String,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct PostInstallStatus {
    pub executable: String,
    pub args: Vec<String>,
    pub completed: bool,
    pub missing_files: Vec<String>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RuntimeDependenciesDto {
    pub dependencies: Vec<DependencyInfo>,
    pub post_install: Option<PostInstallStatus>,
}

fn find_spec(id: &str) -> Option<&'static DepPackageSpec> {
    KNOWN_PACKAGES.iter().find(|p| p.id == id)
}

pub fn inspect_dependencies(
    install_root: &Path,
    manifest: &RuntimeManifestV2,
    gpu_vendor: &str,
) -> RuntimeDependenciesDto {
    let mut ordered_ids: Vec<(String, bool)> = Vec::new();
    let mut seen = HashSet::new();

    if let Some(deps) = &manifest.dependencies {
        for id in &deps.required {
            if seen.insert(id.clone()) {
                ordered_ids.push((id.clone(), true));
            }
        }
        if let Some(opt_list) = deps.optional_by_gpu.get(gpu_vendor) {
            for id in opt_list {
                if seen.insert(id.clone()) {
                    ordered_ids.push((id.clone(), true));
                }
            }
        }
        for opt_list in deps.optional_by_gpu.values() {
            for id in opt_list {
                if seen.insert(id.clone()) {
                    ordered_ids.push((id.clone(), false));
                }
            }
        }
    }

    let dependencies = ordered_ids
        .into_iter()
        .filter_map(|(id, recommended)| {
            let spec = find_spec(&id)?;
            let mut missing_files = Vec::new();
            let mut mismatched_files = Vec::new();
            for member in spec.members {
                let target = if spec.folder.is_empty() {
                    install_root.join(member.file_name)
                } else {
                    install_root.join(spec.folder).join(member.file_name)
                };
                if !target.is_file() {
                    missing_files.push(member.file_name.to_owned());
                    continue;
                }
                if let Some(expected_sha) = member.sha256 {
                    match fs::read(&target) {
                        Ok(bytes) if sha256_hex(&bytes).eq_ignore_ascii_case(expected_sha) => {}
                        _ => mismatched_files.push(member.file_name.to_owned()),
                    }
                }
            }
            let status = if !mismatched_files.is_empty() || (!missing_files.is_empty() && missing_files.len() < spec.members.len()) {
                DependencyStatus::NeedsRepair
            } else if missing_files.is_empty() {
                DependencyStatus::Verified
            } else {
                DependencyStatus::Missing
            };
            Some(DependencyInfo {
                id: spec.id.to_owned(),
                title: spec.title.to_owned(),
                detail: spec.detail.to_owned(),
                status,
                recommended,
                downloadable: download_url_for(spec.id).is_some(),
                missing_files,
                mismatched_files,
            })
        })
        .collect();

    let post_install = manifest
        .dependencies
        .as_ref()
        .and_then(|d| d.post_install.as_ref())
        .map(|pi| {
            let missing: Vec<String> = pi
                .completed_when_files_exist
                .iter()
                .filter(|rel| !install_root.join(rel.replace(['/', '\\'], std::path::MAIN_SEPARATOR_STR)).is_file())
                .cloned()
                .collect();
            PostInstallStatus {
                executable: pi.executable.clone(),
                args: pi.args.clone(),
                completed: missing.is_empty(),
                missing_files: missing,
            }
        });

    RuntimeDependenciesDto {
        dependencies,
        post_install,
    }
}

pub fn install_dependency(
    install_root: &Path,
    package_id: &str,
    emit_progress: &(dyn Fn(DependencyProgress) + Send + Sync),
) -> Result<()> {
    let spec = find_spec(package_id).with_context(|| format!("unknown dependency '{package_id}'"))?;
    let (url, is_archive) = download_url_for(package_id)
        .with_context(|| format!("dependency '{package_id}' is offline-only; use Import file instead"))?;

    emit_progress(DependencyProgress {
        id: package_id.to_owned(),
        bytes: 0,
        total: None,
        message: "Downloading...".to_owned(),
    });

    let client = reqwest::blocking::Client::builder()
        .user_agent("BeyoundLarp/0.1")
        .timeout(std::time::Duration::from_secs(120))
        .build()?;
    let mut resp = client.get(url).send().with_context(|| format!("GET {url}"))?;
    ensure!(
        resp.status().is_success(),
        "HTTP {} downloading {package_id}",
        resp.status().as_u16()
    );
    let total = resp.content_length();
    if let Some(len) = total {
        ensure!(len <= MAX_DOWNLOAD_BYTES, "dependency archive exceeds size limit");
    }

    let mut payload = Vec::new();
    let mut buf = [0u8; 64 * 1024];
    let mut received: u64 = 0;
    loop {
        let n = resp.read(&mut buf)?;
        if n == 0 {
            break;
        }
        received = received.saturating_add(n as u64);
        ensure!(received <= MAX_DOWNLOAD_BYTES, "download exceeded size limit");
        payload.extend_from_slice(&buf[..n]);
        if received.is_multiple_of(512 * 1024) || total == Some(received) {
            emit_progress(DependencyProgress {
                id: package_id.to_owned(),
                bytes: received,
                total,
                message: "Downloading...".to_owned(),
            });
        }
    }

    emit_progress(DependencyProgress {
        id: package_id.to_owned(),
        bytes: received,
        total: Some(received),
        message: "Verifying SHA-256...".to_owned(),
    });

    let dest_dir = if spec.folder.is_empty() {
        install_root.to_path_buf()
    } else {
        install_root.join(spec.folder)
    };
    fs::create_dir_all(&dest_dir)?;

    if is_archive {
        extract_verified_members(&payload, &dest_dir, spec.members)?;
    } else {
        let member = spec.members.first().context("package has no members")?;
        if let Some(expected) = member.sha256 {
            let actual = sha256_hex(&payload);
            ensure!(
                actual.eq_ignore_ascii_case(expected),
                "SHA-256 mismatch for {}: expected {expected}, got {actual}",
                member.file_name
            );
        }
        write_atomic(&dest_dir.join(member.file_name), &payload)?;
    }

    Ok(())
}

pub fn extract_verified_members(
    archive_bytes: &[u8],
    dest_dir: &Path,
    members: &[DepMemberStatic],
) -> Result<()> {
    let cursor = std::io::Cursor::new(archive_bytes);
    let mut zip = ZipArchive::new(cursor).context("opening dependency ZIP archive")?;
    for member in members {
        let archive_name = member.archive_path.unwrap_or(member.file_name);
        let mut entry = zip
            .by_name(archive_name)
            .with_context(|| format!("missing '{archive_name}' inside archive"))?;
        ensure!(
            entry.size() <= MAX_MEMBER_BYTES,
            "archive member '{}' exceeds size limit",
            archive_name
        );
        let mut bytes = Vec::with_capacity(entry.size() as usize);
        entry.read_to_end(&mut bytes)?;
        if let Some(expected) = member.sha256 {
            let actual = sha256_hex(&bytes);
            ensure!(
                actual.eq_ignore_ascii_case(expected),
                "SHA-256 mismatch for {}: expected {expected}, got {actual}",
                member.file_name
            );
        }
        write_atomic(&dest_dir.join(member.file_name), &bytes)?;
    }
    Ok(())
}

pub fn import_dependency_file(
    install_root: &Path,
    package_id: &str,
    source_file: &Path,
) -> Result<String> {
    let spec = find_spec(package_id).with_context(|| format!("unknown dependency '{package_id}'"))?;
    let mut file = File::open(source_file)
        .with_context(|| format!("opening {}", source_file.display()))?;
    let mut bytes = Vec::new();
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 64 * 1024];
    loop {
        let n = file.read(&mut buf)?;
        if n == 0 {
            break;
        }
        ensure!(
            (bytes.len() + n) as u64 <= MAX_MEMBER_BYTES,
            "imported file exceeds size limit"
        );
        hasher.update(&buf[..n]);
        bytes.extend_from_slice(&buf[..n]);
    }
    let actual_sha = format!("{:x}", hasher.finalize());

    let matched = spec.members.iter().find(|m| match m.sha256 {
        Some(expected) => expected.eq_ignore_ascii_case(&actual_sha),
        None => source_file
            .file_name()
            .and_then(|n| n.to_str())
            .is_some_and(|n| n.eq_ignore_ascii_case(m.file_name)),
    });
    let Some(member) = matched else {
        bail!("Imported file SHA-256 ({actual_sha}) does not match any expected file in '{package_id}'.");
    };

    let dest_dir = if spec.folder.is_empty() {
        install_root.to_path_buf()
    } else {
        install_root.join(spec.folder)
    };
    fs::create_dir_all(&dest_dir)?;
    write_atomic(&dest_dir.join(member.file_name), &bytes)?;
    Ok(member.file_name.to_owned())
}

pub fn run_post_install_hook(install_root: &Path, manifest: &RuntimeManifestV2) -> Result<()> {
    let hook = manifest
        .dependencies
        .as_ref()
        .and_then(|d| d.post_install.as_ref())
        .context("runtime does not declare a postInstall step")?;

    let root_canon = fs::canonicalize(install_root)?;
    let exe_canon = fs::canonicalize(root_canon.join(&hook.executable))
        .with_context(|| format!("missing postInstall executable '{}'", hook.executable))?;
    ensure!(
        exe_canon.starts_with(&root_canon) && exe_canon.is_file(),
        "postInstall executable '{}' escapes installation directory",
        hook.executable
    );
    let root_clean = platform::strip_verbatim_prefix(&root_canon);
    let exe_clean = platform::strip_verbatim_prefix(&exe_canon);

    let mut cmd = if hook.executable.to_ascii_lowercase().ends_with(".ps1") {
        let mut c = Command::new(platform::find_windows_powershell());
        c.args(["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File"])
            .arg(&exe_clean)
            .args(&hook.args);
        c
    } else {
        let mut c = Command::new(&exe_clean);
        c.args(&hook.args);
        c
    };
    cmd.current_dir(&root_clean);
    platform::configure_child_window(&mut cmd, true);

    let output = cmd.output().context("running postInstall hook")?;
    ensure!(
        output.status.success(),
        "postInstall failed (code={:?}): {}",
        output.status.code(),
        String::from_utf8_lossy(&output.stderr).trim()
    );

    for rel in &hook.completed_when_files_exist {
        let expected = root_canon.join(rel.replace(['/', '\\'], std::path::MAIN_SEPARATOR_STR));
        ensure!(
            expected.is_file(),
            "postInstall finished but '{rel}' is still missing"
        );
    }
    Ok(())
}

fn write_atomic(target: &Path, bytes: &[u8]) -> Result<()> {
    let tmp = target.with_extension("dep.tmp");
    let mut f = File::create(&tmp)?;
    f.write_all(bytes)?;
    f.flush()?;
    drop(f);
    fs::rename(&tmp, target)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::{default_catalog_dir, load_catalog_from_dir};

    fn temp_dir(label: &str) -> std::path::PathBuf {
        let nanos = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let path = std::env::temp_dir().join(format!("beyound-larp-deps-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn inspects_dependencies_by_gpu_vendor_and_sha256() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).expect("catalog");
        let vodka = &catalog.iter().find(|r| r.manifest.id == "vodka").expect("vodka").manifest;
        let root = temp_dir("inspect");

        let dto = inspect_dependencies(&root, vodka, "nvidia");
        let agility = dto.dependencies.iter().find(|d| d.id == "d3d12-agility-1.620.2").expect("agility");
        assert_eq!(agility.status, DependencyStatus::Missing);
        assert!(agility.recommended);

        let dlss = dto.dependencies.iter().find(|d| d.id == "dlss-310.9.16").expect("dlss");
        assert!(dlss.recommended);

        let fsr = dto.dependencies.iter().find(|d| d.id == "fsr-dx12").expect("fsr");
        assert!(!fsr.recommended);

        // Wrong content marks NeedsRepair
        fs::create_dir_all(root.join("dlss")).expect("mkdir");
        fs::write(root.join("dlss").join("nvngx_dlss.dll"), b"wrong").expect("write");
        let dto2 = inspect_dependencies(&root, vodka, "nvidia");
        let dlss2 = dto2.dependencies.iter().find(|d| d.id == "dlss-310.9.16").expect("dlss");
        assert_eq!(dlss2.status, DependencyStatus::NeedsRepair);
        assert_eq!(dlss2.mismatched_files, vec!["nvngx_dlss.dll"]);

        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn extracts_zip_members_and_rejects_bad_import_sha256() {
        let dest = temp_dir("zip");
        let content = b"fake-dll-bytes";
        let expected_sha = Box::leak(sha256_hex(content).into_boxed_str());
        let members = [DepMemberStatic {
            file_name: "test.dll",
            archive_path: Some("bin/test.dll"),
            sha256: Some(expected_sha),
        }];

        let mut buf = Vec::new();
        {
            let mut zw = zip::ZipWriter::new(std::io::Cursor::new(&mut buf));
            zw.start_file("bin/test.dll", zip::write::SimpleFileOptions::default()).expect("start");
            zw.write_all(content).expect("write");
            zw.finish().expect("finish");
        }

        extract_verified_members(&buf, &dest, &members).expect("extract verified");
        assert_eq!(fs::read(dest.join("test.dll")).expect("read"), content);

        let bad_file = dest.join("bad.dll");
        fs::write(&bad_file, b"tampered").expect("bad");
        let err = import_dependency_file(&dest, "sdl3-3.4.20", &bad_file).expect_err("must reject");
        assert!(err.to_string().contains("SHA-256"), "{err}");

        let _ = fs::remove_dir_all(&dest);
    }
}
