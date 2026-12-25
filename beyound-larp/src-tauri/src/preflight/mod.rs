pub mod integrity;

use std::collections::BTreeMap;
use std::path::Path;
#[cfg(windows)]
use std::process::Command;

use anyhow::{Context, Result, bail};
use serde::{Deserialize, Serialize};

#[cfg(windows)]
use crate::platform;
use crate::workspace::WorkspacePaths;

#[derive(Debug, Clone, Copy, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "kebab-case")]
pub enum CheckStatus {
    Ok,
    Warn,
    Bad,
    Info,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RemediationPlan {
    pub id: String,
    pub title: String,
    pub title_key: String,
    pub explanation: String,
    pub explanation_key: String,
    pub command_preview: String,
    pub requires_elevation: bool,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct RemediationResult {
    pub message_key: String,
    pub params: BTreeMap<String, String>,
    pub fallback_message: String,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct HealthCheck {
    pub id: String,
    pub title_key: String,
    pub status: CheckStatus,
    pub summary: String,
    pub summary_key: String,
    pub detail: String,
    pub detail_key: String,
    pub params: BTreeMap<String, String>,
    pub remediation: Option<RemediationPlan>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct HardwareFacts {
    pub os: String,
    pub gpu_name: String,
    pub gpu_vendor: String,
    pub vram_gb: f64,
    pub nvidia_driver: Option<String>,
    pub driver_version: Option<String>,
    pub has_multiple_gpus: bool,
    pub gpu_high_perf_set: Option<bool>,
    pub ram_gb: f64,
    pub free_disk_gb: f64,
    pub hags_enabled: Option<bool>,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SystemHealthReport {
    pub facts: HardwareFacts,
    pub checks: Vec<HealthCheck>,
    pub issue_count: usize,
}

#[derive(Debug, Clone)]
pub struct RawGpuAdapter {
    pub name: String,
    pub vram_bytes: u64,
    pub driver_version: Option<String>,
}

const CONFLICT_PROCESSES: &[(&str, &str)] = &[
    ("rtss.exe", "RivaTuner Statistics Server"),
    ("msiafterburner.exe", "MSI Afterburner"),
    ("ds4windows.exe", "DS4Windows"),
    ("rewasd.exe", "reWASD"),
    ("specialk64.exe", "Special K"),
];

pub fn parse_nvidia_driver_version(raw: &str) -> Option<(u32, u32)> {
    // Windows WMI/DXGI reports a.b.c.d, e.g. 32.0.15.7216 -> 572.16
    let parts: Vec<&str> = raw.trim().split('.').collect();
    if parts.len() != 4 {
        return None;
    }
    let c = parts[2];
    let d = parts[3];
    if c.is_empty()
        || d.len() < 4
        || !c.chars().all(|ch| ch.is_ascii_digit())
        || !d.chars().all(|ch| ch.is_ascii_digit())
    {
        return None;
    }
    let major_prefix = c.chars().last()?.to_digit(10)?;
    let major_tail: u32 = d[..2].parse().ok()?;
    let minor: u32 = d[2..4].parse().ok()?;
    Some((major_prefix * 100 + major_tail, minor))
}

pub fn parse_registry_vram_bytes(val: &serde_json::Value) -> Option<u64> {
    match val {
        serde_json::Value::Number(n) => n.as_u64(),
        serde_json::Value::String(s) => s.trim().parse::<u64>().ok(),
        serde_json::Value::Array(arr) => {
            let mut bytes = Vec::with_capacity(arr.len());
            for item in arr {
                let b = item.as_u64()?;
                if b > 255 {
                    return None;
                }
                bytes.push(b as u8);
            }
            if bytes.len() == 8 {
                let mut buf = [0u8; 8];
                buf.copy_from_slice(&bytes);
                Some(u64::from_le_bytes(buf))
            } else if bytes.len() == 4 {
                let mut buf = [0u8; 4];
                buf.copy_from_slice(&bytes);
                Some(u64::from(u32::from_le_bytes(buf)))
            } else {
                None
            }
        }
        _ => None,
    }
}

pub fn pick_best_gpu(
    adapters: &[RawGpuAdapter],
) -> (String, f64, Option<String>, Option<String>, bool) {
    let real: Vec<&RawGpuAdapter> = adapters
        .iter()
        .filter(|a| {
            let trimmed = a.name.trim();
            !trimmed.is_empty() && !trimmed.to_ascii_lowercase().contains("basic display")
        })
        .collect();

    let has_multiple_gpus = real.len() >= 2;
    let Some(best) = real.into_iter().max_by_key(|a| a.vram_bytes) else {
        return ("Unknown".to_owned(), 0.0, None, None, false);
    };

    let name = best.name.trim().to_owned();
    let vendor = classify_gpu_vendor(&name);
    let vram_gb = best.vram_bytes as f64 / (1u64 << 30) as f64;
    let raw_driver = best
        .driver_version
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(str::to_owned);

    let (nvidia_driver, driver_version) = if vendor == "nvidia" {
        let formatted = raw_driver
            .as_deref()
            .and_then(parse_nvidia_driver_version)
            .map(|(maj, min)| format!("{maj}.{min:02}"));
        let display = formatted.clone().or(raw_driver);
        (formatted, display)
    } else {
        (None, raw_driver)
    };

    (name, vram_gb, nvidia_driver, driver_version, has_multiple_gpus)
}

pub fn detect_conflicts(processes: &[String]) -> Vec<String> {
    let mut found = Vec::new();
    for (image, label) in CONFLICT_PROCESSES {
        if processes.iter().any(|p| p.eq_ignore_ascii_case(image)) {
            found.push((*label).to_owned());
        }
    }
    found
}

pub fn classify_gpu_vendor(name: &str) -> &'static str {
    let lower = name.to_ascii_lowercase();
    if lower.contains("nvidia")
        || lower.contains("geforce")
        || lower.contains("rtx")
        || lower.contains("gtx")
    {
        "nvidia"
    } else if lower.contains("amd") || lower.contains("radeon") {
        "amd"
    } else if lower.contains("intel") || lower.contains("arc") {
        "intel"
    } else {
        "unknown"
    }
}

fn params_from(pairs: &[(&str, String)]) -> BTreeMap<String, String> {
    let mut map = BTreeMap::new();
    for (k, v) in pairs {
        map.insert((*k).to_owned(), v.clone());
    }
    map
}

pub fn evaluate_checks(
    facts: &HardwareFacts,
    processes: &[String],
    last_integrity: Option<&integrity::IntegrityReport>,
    target_exe: Option<&str>,
) -> SystemHealthReport {
    let mut checks = Vec::new();

    // 1. GPU
    let gpu_status = if facts.gpu_name.is_empty()
        || facts.gpu_name == "Unknown"
        || (facts.vram_gb > 0.0 && facts.vram_gb < 6.0)
    {
        CheckStatus::Warn
    } else {
        CheckStatus::Ok
    };
    let (gpu_summary, gpu_summary_key, gpu_params) = if facts.vram_gb > 0.0 {
        let vram_str = format!("{:.1}", facts.vram_gb);
        (
            format!("{} ({vram_str} GB VRAM)", facts.gpu_name),
            "system.summary.gpu_vram".to_owned(),
            params_from(&[
                ("gpu", facts.gpu_name.clone()),
                ("vram", vram_str),
                ("vendor", facts.gpu_vendor.clone()),
            ]),
        )
    } else {
        (
            facts.gpu_name.clone(),
            "system.summary.gpu_only".to_owned(),
            params_from(&[
                ("gpu", facts.gpu_name.clone()),
                ("vendor", facts.gpu_vendor.clone()),
            ]),
        )
    };
    let high_perf_already_set = facts.gpu_high_perf_set == Some(true);
    let (gpu_detail, gpu_detail_key) = if high_perf_already_set {
        (
            format!(
                "Vendor: {} · High-performance GPU preference is already enabled.",
                facts.gpu_vendor
            ),
            "system.detail.gpu_high_perf_ok".to_owned(),
        )
    } else {
        (
            format!("Vendor: {}", facts.gpu_vendor),
            "system.detail.gpu_vendor".to_owned(),
        )
    };
    checks.push(HealthCheck {
        id: "gpu".to_owned(),
        title_key: "system.check.gpu".to_owned(),
        status: gpu_status,
        summary: gpu_summary,
        summary_key: gpu_summary_key,
        detail: gpu_detail,
        detail_key: gpu_detail_key,
        params: gpu_params,
        remediation: target_exe
            .filter(|_| cfg!(windows) && !high_perf_already_set)
            .map(|exe| RemediationPlan {
                id: "set_gpu_high_perf".to_owned(),
                title: "Prefer discrete high-performance GPU".to_owned(),
                title_key: "system.remediation.gpu_title".to_owned(),
                explanation: "Writes GpuPreference=2 for the selected executable under HKCU DirectX UserGpuPreferences.".to_owned(),
                explanation_key: "system.remediation.gpu_explanation".to_owned(),
                command_preview: format!(
                    "HKCU\\Software\\Microsoft\\DirectX\\UserGpuPreferences [{exe}] = GpuPreference=2;"
                ),
                requires_elevation: false,
            }),
    });

    // 2. NVIDIA driver check
    if facts.gpu_vendor == "nvidia" {
        let (status, summary, summary_key, detail, detail_key, params) =
            match facts.nvidia_driver.as_deref() {
                Some(ver) => {
                    let parsed = ver
                        .split_once('.')
                        .and_then(|(maj, _)| maj.parse::<u32>().ok());
                    let p = params_from(&[("driver", ver.to_owned())]);
                    if parsed.is_some_and(|m| m < 560) {
                        (
                            CheckStatus::Warn,
                            format!("NVIDIA {ver}"),
                            "system.summary.driver_nvidia".to_owned(),
                            "Driver older than 560.xx may cause D3D12 shader crashes.".to_owned(),
                            "system.detail.driver_outdated".to_owned(),
                            p,
                        )
                    } else {
                        (
                            CheckStatus::Ok,
                            format!("NVIDIA {ver}"),
                            "system.summary.driver_nvidia".to_owned(),
                            "Driver version meets baseline requirements.".to_owned(),
                            "system.detail.driver_ok".to_owned(),
                            p,
                        )
                    }
                }
                None => (
                    CheckStatus::Info,
                    "NVIDIA driver version unavailable".to_owned(),
                    "system.summary.driver_unavailable".to_owned(),
                    "Could not read the Windows user-mode driver version.".to_owned(),
                    "system.detail.driver_unavailable".to_owned(),
                    BTreeMap::new(),
                ),
            };
        checks.push(HealthCheck {
            id: "driver".to_owned(),
            title_key: "system.check.driver".to_owned(),
            status,
            summary,
            summary_key,
            detail,
            detail_key,
            params,
            remediation: None,
        });
    }

    // 3. HAGS (Windows)
    if let Some(enabled) = facts.hags_enabled {
        checks.push(HealthCheck {
            id: "hags".to_owned(),
            title_key: "system.check.hags".to_owned(),
            status: if enabled {
                CheckStatus::Ok
            } else {
                CheckStatus::Warn
            },
            summary: if enabled {
                "Enabled".to_owned()
            } else {
                "Disabled".to_owned()
            },
            summary_key: if enabled {
                "system.summary.hags_enabled".to_owned()
            } else {
                "system.summary.hags_disabled".to_owned()
            },
            detail: if enabled {
                "Hardware-accelerated GPU scheduling is active (HwSchMode=2).".to_owned()
            } else {
                "Frame generation and low-latency scheduling work best with HAGS enabled (requires reboot).".to_owned()
            },
            detail_key: if enabled {
                "system.detail.hags_ok".to_owned()
            } else {
                "system.detail.hags_disabled".to_owned()
            },
            params: BTreeMap::new(),
            remediation: if enabled || !cfg!(windows) {
                None
            } else {
                Some(RemediationPlan {
                    id: "enable_hags".to_owned(),
                    title: "Enable Hardware-accelerated GPU scheduling (HAGS)".to_owned(),
                    title_key: "system.remediation.hags_title".to_owned(),
                    explanation: "Sets HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\\HwSchMode = 2. A Windows restart is required.".to_owned(),
                    explanation_key: "system.remediation.hags_explanation".to_owned(),
                    command_preview: "reg add \"HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\" /v HwSchMode /t REG_DWORD /d 2 /f".to_owned(),
                    requires_elevation: true,
                })
            },
        });
    }

    // 4. RAM
    let ram_status = if facts.ram_gb <= 0.0 {
        CheckStatus::Info
    } else if facts.ram_gb < 15.0 {
        CheckStatus::Warn
    } else {
        CheckStatus::Ok
    };
    let (ram_summary, ram_summary_key, ram_params) = if facts.ram_gb > 0.0 {
        let ram_str = format!("{:.1}", facts.ram_gb);
        (
            format!("{ram_str} GB RAM"),
            "system.summary.ram".to_owned(),
            params_from(&[("ram", ram_str)]),
        )
    } else {
        (
            "Unknown".to_owned(),
            "system.summary.unknown".to_owned(),
            BTreeMap::new(),
        )
    };
    checks.push(HealthCheck {
        id: "memory".to_owned(),
        title_key: "system.check.memory".to_owned(),
        status: ram_status,
        summary: ram_summary,
        summary_key: ram_summary_key,
        detail: if ram_status == CheckStatus::Warn {
            "Less than 16 GB RAM detected. Close background apps and keep a healthy pagefile."
                .to_owned()
        } else {
            "System memory meets baseline requirements.".to_owned()
        },
        detail_key: if ram_status == CheckStatus::Warn {
            "system.detail.ram_low".to_owned()
        } else {
            "system.detail.ram_ok".to_owned()
        },
        params: ram_params,
        remediation: None,
    });

    // 5. Disk space
    let disk_status = if facts.free_disk_gb <= 0.0 {
        CheckStatus::Info
    } else if facts.free_disk_gb < 15.0 {
        CheckStatus::Bad
    } else if facts.free_disk_gb < 30.0 {
        CheckStatus::Warn
    } else {
        CheckStatus::Ok
    };
    let (disk_summary, disk_summary_key, disk_params) = if facts.free_disk_gb > 0.0 {
        let disk_str = format!("{:.1}", facts.free_disk_gb);
        (
            format!("{disk_str} GB free"),
            "system.summary.disk".to_owned(),
            params_from(&[("disk", disk_str)]),
        )
    } else {
        (
            "Unknown".to_owned(),
            "system.summary.unknown".to_owned(),
            BTreeMap::new(),
        )
    };
    checks.push(HealthCheck {
        id: "disk".to_owned(),
        title_key: "system.check.disk".to_owned(),
        status: disk_status,
        summary: disk_summary,
        summary_key: disk_summary_key,
        detail: "Available space on the workspace / shader cache volume.".to_owned(),
        detail_key: "system.detail.disk".to_owned(),
        params: disk_params,
        remediation: None,
    });

    // 6. Conflicting overlays / remappers
    let conflicts = detect_conflicts(processes);
    let conflicts_joined = conflicts.join(", ");
    checks.push(HealthCheck {
        id: "conflicts".to_owned(),
        title_key: "system.check.conflicts".to_owned(),
        status: if conflicts.is_empty() {
            CheckStatus::Ok
        } else {
            CheckStatus::Warn
        },
        summary: if conflicts.is_empty() {
            "None detected".to_owned()
        } else {
            conflicts_joined.clone()
        },
        summary_key: if conflicts.is_empty() {
            "system.summary.conflicts_none".to_owned()
        } else {
            "system.summary.conflicts_found".to_owned()
        },
        detail: if conflicts.is_empty() {
            "No known conflicting overlays or controller remappers are running.".to_owned()
        } else {
            "Overlays and remappers may conflict with D3D12 hooks or DualSense input.".to_owned()
        },
        detail_key: if conflicts.is_empty() {
            "system.detail.conflicts_ok".to_owned()
        } else {
            "system.detail.conflicts_found".to_owned()
        },
        params: if conflicts.is_empty() {
            BTreeMap::new()
        } else {
            params_from(&[("conflicts", conflicts_joined)])
        },
        remediation: None,
    });

    // 7. Game integrity (CYBERLEEK)
    let (int_status, int_summary, int_summary_key, int_detail, int_detail_key, int_params) =
        match last_integrity {
            Some(rep) if rep.passed => (
                CheckStatus::Ok,
                format!("Verified ({}/{}) · CYBERLEEK", rep.ok_files, rep.total_files),
                "system.summary.integrity_ok".to_owned(),
                "All checked files matched SHA-256.".to_owned(),
                "system.detail.integrity_ok".to_owned(),
                params_from(&[
                    ("ok", rep.ok_files.to_string()),
                    ("total", rep.total_files.to_string()),
                ]),
            ),
            Some(rep) => (
                CheckStatus::Bad,
                format!("{} mismatch(es) · CYBERLEEK", rep.mismatches.len()),
                "system.summary.integrity_bad".to_owned(),
                format!("Verified {}/{} files.", rep.ok_files, rep.total_files),
                "system.detail.integrity_bad".to_owned(),
                params_from(&[
                    ("count", rep.mismatches.len().to_string()),
                    ("ok", rep.ok_files.to_string()),
                    ("total", rep.total_files.to_string()),
                ]),
            ),
            None => (
                CheckStatus::Info,
                "Not verified yet · CYBERLEEK".to_owned(),
                "system.summary.integrity_pending".to_owned(),
                "Run game integrity validation from System → Integrity.".to_owned(),
                "system.detail.integrity_pending".to_owned(),
                BTreeMap::new(),
            ),
        };
    checks.push(HealthCheck {
        id: "integrity".to_owned(),
        title_key: "system.check.integrity".to_owned(),
        status: int_status,
        summary: int_summary,
        summary_key: int_summary_key,
        detail: int_detail,
        detail_key: int_detail_key,
        params: int_params,
        remediation: None,
    });

    let issue_count = checks
        .iter()
        .filter(|c| matches!(c.status, CheckStatus::Warn | CheckStatus::Bad))
        .count();

    SystemHealthReport {
        facts: facts.clone(),
        checks,
        issue_count,
    }
}

pub fn run_system_health(paths: &WorkspacePaths, target_exe: Option<&str>) -> SystemHealthReport {
    let facts = collect_hardware_facts(&paths.root, target_exe);
    let processes = list_running_processes();
    let last_integrity = integrity::load_last_report(paths);
    evaluate_checks(&facts, &processes, last_integrity.as_ref(), target_exe)
}

pub fn apply_remediation(id: &str, target_exe: Option<&str>) -> Result<RemediationResult> {
    match id {
        "enable_hags" => {
            #[cfg(windows)]
            {
                let script = "Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers' -Name 'HwSchMode' -Value 2 -Type DWord -Force";
                run_elevated_powershell(script)?;
                Ok(RemediationResult {
                    message_key: "system.remediation.hags_done".to_owned(),
                    params: BTreeMap::new(),
                    fallback_message: "HAGS enabled (HwSchMode=2). Restart Windows to apply."
                        .to_owned(),
                })
            }
            #[cfg(not(windows))]
            {
                bail!("HAGS remediation is only available on Windows.");
            }
        }
        "set_gpu_high_perf" => {
            let exe = target_exe.context("no executable path available")?;
            #[cfg(windows)]
            {
                let mut cmd = Command::new("reg.exe");
                cmd.args([
                    "add",
                    r"HKCU\Software\Microsoft\DirectX\UserGpuPreferences",
                    "/v",
                    exe,
                    "/t",
                    "REG_SZ",
                    "/d",
                    "GpuPreference=2;",
                    "/f",
                ]);
                platform::configure_child_window(&mut cmd, true);
                let status = cmd.status().context("running reg.exe")?;
                if !status.success() {
                    bail!("reg.exe exited with code {:?}", status.code());
                }
                Ok(RemediationResult {
                    message_key: "system.remediation.gpu_done".to_owned(),
                    params: params_from(&[("exe", exe.to_owned())]),
                    fallback_message: format!("High-performance GPU preference saved for {exe}."),
                })
            }
            #[cfg(not(windows))]
            {
                let _ = exe;
                bail!("DirectX GPU preference is only available on Windows.");
            }
        }
        other => bail!("unknown remediation id '{other}'"),
    }
}

#[cfg(windows)]
fn run_elevated_powershell(script: &str) -> Result<()> {
    let escaped = script.replace('\'', "''");
    let outer = format!(
        "try {{ $p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ErrorAction Stop -ArgumentList '-NoProfile','-NonInteractive','-Command','{escaped}' }} catch {{ exit 1223 }}; if (-not $p) {{ exit 1223 }}; exit $p.ExitCode"
    );
    let mut cmd = Command::new(platform::find_windows_powershell());
    cmd.args([
        "-NoProfile",
        "-NonInteractive",
        "-WindowStyle",
        "Hidden",
        "-Command",
        &outer,
    ]);
    platform::configure_child_window(&mut cmd, true);
    let status = cmd.status().context("starting elevated PowerShell")?;
    if !status.success() {
        if status.code() == Some(1223) {
            bail!("Administrator prompt was cancelled.");
        }
        bail!("Elevated command failed with exit code {:?}.", status.code());
    }
    Ok(())
}

fn collect_hardware_facts(workspace_root: &Path, target_exe: Option<&str>) -> HardwareFacts {
    let (gpu_name, vram_gb, nvidia_driver, driver_version, has_multiple_gpus) = probe_gpu();
    let gpu_vendor = classify_gpu_vendor(&gpu_name).to_owned();
    let gpu_high_perf_set = probe_gpu_high_perf_set(target_exe);
    HardwareFacts {
        os: std::env::consts::OS.to_owned(),
        gpu_name,
        gpu_vendor,
        vram_gb,
        nvidia_driver,
        driver_version,
        has_multiple_gpus,
        gpu_high_perf_set,
        ram_gb: probe_ram_gb(),
        free_disk_gb: probe_free_disk_gb(workspace_root),
        hags_enabled: probe_hags(),
    }
}

fn probe_gpu_high_perf_set(target_exe: Option<&str>) -> Option<bool> {
    let exe = target_exe?.trim();
    if exe.is_empty() {
        return None;
    }
    #[cfg(windows)]
    {
        use windows_sys::Win32::System::Registry::{
            HKEY, HKEY_CURRENT_USER, KEY_READ, RegCloseKey, RegOpenKeyExW, RegQueryValueExW,
        };
        let subkey: Vec<u16> = "Software\\Microsoft\\DirectX\\UserGpuPreferences\0"
            .encode_utf16()
            .collect();
        let mut value_name: Vec<u16> = exe.encode_utf16().collect();
        value_name.push(0);

        let mut hkey: HKEY = std::ptr::null_mut();
        if unsafe { RegOpenKeyExW(HKEY_CURRENT_USER, subkey.as_ptr(), 0, KEY_READ, &mut hkey) }
            != 0
        {
            return Some(false);
        }

        let mut size: u32 = 0;
        let query_len = unsafe {
            RegQueryValueExW(
                hkey,
                value_name.as_ptr(),
                std::ptr::null_mut(),
                std::ptr::null_mut(),
                std::ptr::null_mut(),
                &mut size,
            )
        };
        if query_len != 0 || size == 0 {
            unsafe {
                RegCloseKey(hkey);
            }
            return Some(false);
        }

        let mut buf: Vec<u8> = vec![0u8; size as usize];
        let query_data = unsafe {
            RegQueryValueExW(
                hkey,
                value_name.as_ptr(),
                std::ptr::null_mut(),
                std::ptr::null_mut(),
                buf.as_mut_ptr(),
                &mut size,
            )
        };
        unsafe {
            RegCloseKey(hkey);
        }
        if query_data != 0 {
            return Some(false);
        }

        let u16_len = (size as usize) / 2;
        let mut wide = Vec::with_capacity(u16_len);
        for chunk in buf[..u16_len * 2].as_chunks::<2>().0 {
            wide.push(u16::from_le_bytes(*chunk));
        }
        let end = wide.iter().position(|&c| c == 0).unwrap_or(wide.len());
        let text = String::from_utf16_lossy(&wide[..end]);
        Some(text.to_ascii_lowercase().contains("gpupreference=2"))
    }
    #[cfg(not(windows))]
    {
        None
    }
}

fn probe_ram_gb() -> f64 {
    #[cfg(windows)]
    {
        use windows_sys::Win32::System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX};
        let mut status: MEMORYSTATUSEX = unsafe { std::mem::zeroed() };
        status.dwLength = std::mem::size_of::<MEMORYSTATUSEX>() as u32;
        if unsafe { GlobalMemoryStatusEx(&mut status) } != 0 {
            return status.ullTotalPhys as f64 / (1u64 << 30) as f64;
        }
        0.0
    }
    #[cfg(target_os = "linux")]
    {
        std::fs::read_to_string("/proc/meminfo")
            .ok()
            .and_then(|txt| {
                txt.lines()
                    .find(|l| l.starts_with("MemTotal:"))
                    .and_then(|l| l.split_whitespace().nth(1))
                    .and_then(|v| v.parse::<f64>().ok())
                    .map(|kb| kb / (1024.0 * 1024.0))
            })
            .unwrap_or(0.0)
    }
    #[cfg(not(any(windows, target_os = "linux")))]
    {
        0.0
    }
}

fn probe_free_disk_gb(path: &Path) -> f64 {
    #[cfg(windows)]
    {
        use std::os::windows::ffi::OsStrExt;
        use windows_sys::Win32::Storage::FileSystem::GetDiskFreeSpaceExW;

        let target = if path.exists() {
            path
        } else {
            path.parent().unwrap_or(Path::new(r"C:\"))
        };
        let mut wide: Vec<u16> = target.as_os_str().encode_wide().collect();
        wide.push(0);
        let mut free_bytes: u64 = 0;
        let ok = unsafe {
            GetDiskFreeSpaceExW(
                wide.as_ptr(),
                &mut free_bytes,
                std::ptr::null_mut(),
                std::ptr::null_mut(),
            )
        };
        if ok != 0 {
            return free_bytes as f64 / (1u64 << 30) as f64;
        }
        0.0
    }
    #[cfg(not(windows))]
    {
        let _ = path;
        0.0
    }
}

fn probe_hags() -> Option<bool> {
    #[cfg(windows)]
    {
        use windows_sys::Win32::System::Registry::{
            HKEY, HKEY_LOCAL_MACHINE, KEY_READ, RegCloseKey, RegOpenKeyExW, RegQueryValueExW,
        };
        let subkey: Vec<u16> = "SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\0"
            .encode_utf16()
            .collect();
        let value_name: Vec<u16> = "HwSchMode\0".encode_utf16().collect();
        let mut hkey: HKEY = std::ptr::null_mut();
        if unsafe { RegOpenKeyExW(HKEY_LOCAL_MACHINE, subkey.as_ptr(), 0, KEY_READ, &mut hkey) }
            != 0
        {
            return None;
        }
        let mut data: u32 = 0;
        let mut size: u32 = std::mem::size_of::<u32>() as u32;
        let status = unsafe {
            RegQueryValueExW(
                hkey,
                value_name.as_ptr(),
                std::ptr::null_mut(),
                std::ptr::null_mut(),
                (&mut data as *mut u32).cast::<u8>(),
                &mut size,
            )
        };
        unsafe {
            RegCloseKey(hkey);
        }
        if status == 0 { Some(data == 2) } else { None }
    }
    #[cfg(not(windows))]
    {
        None
    }
}

fn probe_gpu() -> (String, f64, Option<String>, Option<String>, bool) {
    #[cfg(windows)]
    {
        let reg_adapters = probe_gpu_registry();
        if reg_adapters.iter().any(|a| a.vram_bytes > 0) {
            return pick_best_gpu(&reg_adapters);
        }
        let wmi_adapters = probe_gpu_wmi();
        if !wmi_adapters.is_empty() {
            return pick_best_gpu(&wmi_adapters);
        }
        pick_best_gpu(&reg_adapters)
    }
    #[cfg(not(windows))]
    {
        ("Unknown".to_owned(), 0.0, None, None, false)
    }
}

#[cfg(windows)]
fn probe_gpu_registry() -> Vec<RawGpuAdapter> {
    let script = "Get-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\Class\\{4d36e968-e325-11ce-bfc1-08002be10318}\\0*' -ErrorAction SilentlyContinue | Where-Object { $_.DriverDesc } | ForEach-Object { [pscustomobject]@{ Name=$_.DriverDesc; QwMem=$_.'HardwareInformation.qwMemorySize'; Mem=$_.'HardwareInformation.MemorySize'; DriverVersion=$_.DriverVersion } } | ConvertTo-Json -Compress";
    let mut cmd = Command::new(platform::find_windows_powershell());
    cmd.args(["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script]);
    platform::configure_child_window(&mut cmd, true);

    let Ok(out) = cmd.output() else {
        return Vec::new();
    };
    if !out.status.success() {
        return Vec::new();
    }
    let Ok(val) = serde_json::from_slice::<serde_json::Value>(&out.stdout) else {
        return Vec::new();
    };
    let items: Vec<&serde_json::Value> = match &val {
        serde_json::Value::Array(arr) => arr.iter().collect(),
        obj @ serde_json::Value::Object(_) => vec![obj],
        _ => Vec::new(),
    };
    items
        .into_iter()
        .filter_map(|v| {
            let name = v.get("Name")?.as_str()?.trim().to_owned();
            if name.is_empty() {
                return None;
            }
            let qw_bytes = v.get("QwMem").and_then(parse_registry_vram_bytes);
            let mem_bytes = v.get("Mem").and_then(parse_registry_vram_bytes);
            let vram_bytes = qw_bytes.or(mem_bytes).unwrap_or(0);
            let driver_version = v
                .get("DriverVersion")
                .and_then(serde_json::Value::as_str)
                .map(str::to_owned);
            Some(RawGpuAdapter {
                name,
                vram_bytes,
                driver_version,
            })
        })
        .collect()
}

#[cfg(windows)]
fn probe_gpu_wmi() -> Vec<RawGpuAdapter> {
    let mut cmd = Command::new(platform::find_windows_powershell());
    cmd.args([
        "-NoLogo",
        "-NoProfile",
        "-NonInteractive",
        "-Command",
        "Get-CimInstance Win32_VideoController | Select-Object Name,AdapterRAM,DriverVersion | ConvertTo-Json -Compress",
    ]);
    platform::configure_child_window(&mut cmd, true);
    let Ok(out) = cmd.output() else {
        return Vec::new();
    };
    if !out.status.success() {
        return Vec::new();
    }
    let Ok(val) = serde_json::from_slice::<serde_json::Value>(&out.stdout) else {
        return Vec::new();
    };
    let items: Vec<&serde_json::Value> = match &val {
        serde_json::Value::Array(arr) => arr.iter().collect(),
        obj @ serde_json::Value::Object(_) => vec![obj],
        _ => Vec::new(),
    };
    items
        .into_iter()
        .filter_map(|v| {
            let name = v.get("Name")?.as_str()?.trim().to_owned();
            if name.is_empty() {
                return None;
            }
            let vram_bytes = v
                .get("AdapterRAM")
                .and_then(parse_registry_vram_bytes)
                .unwrap_or(0);
            let driver_version = v
                .get("DriverVersion")
                .and_then(serde_json::Value::as_str)
                .map(str::to_owned);
            Some(RawGpuAdapter {
                name,
                vram_bytes,
                driver_version,
            })
        })
        .collect()
}

fn list_running_processes() -> Vec<String> {
    #[cfg(windows)]
    {
        let mut cmd = Command::new("tasklist.exe");
        cmd.args(["/FO", "CSV", "/NH"]);
        platform::configure_child_window(&mut cmd, true);
        if let Ok(out) = cmd.output()
            && out.status.success()
        {
            return String::from_utf8_lossy(&out.stdout)
                .lines()
                .filter_map(|line| {
                    line.trim()
                        .strip_prefix('"')?
                        .split('"')
                        .next()
                        .map(str::to_ascii_lowercase)
                })
                .collect();
        }
        Vec::new()
    }
    #[cfg(not(windows))]
    {
        Vec::new()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_nvidia_driver_version_correctly() {
        assert_eq!(parse_nvidia_driver_version("32.0.15.7216"), Some((572, 16)));
        assert_eq!(parse_nvidia_driver_version("31.0.15.5123"), Some((551, 23)));
        assert_eq!(parse_nvidia_driver_version("invalid"), None);
    }

    #[test]
    fn parses_64bit_registry_vram_and_ignores_nvidia_formula_for_amd() {
        // 17095983104 bytes (~15.92 GiB) as little-endian REG_BINARY 8-byte array
        let le_bytes: Vec<serde_json::Value> = 17_095_983_104u64
            .to_le_bytes()
            .into_iter()
            .map(|b| serde_json::json!(b))
            .collect();
        assert_eq!(
            parse_registry_vram_bytes(&serde_json::Value::Array(le_bytes)),
            Some(17_095_983_104)
        );
        assert_eq!(
            parse_registry_vram_bytes(&serde_json::json!(17_095_983_104u64)),
            Some(17_095_983_104)
        );
        assert_eq!(
            parse_registry_vram_bytes(&serde_json::json!("536870912")),
            Some(536_870_912)
        );

        let adapters = vec![
            RawGpuAdapter {
                name: "AMD Radeon 760M Graphics".to_owned(),
                vram_bytes: 536_870_912,
                driver_version: Some("32.0.32031.5009".to_owned()),
            },
            RawGpuAdapter {
                name: "AMD Radeon RX 9060 XT".to_owned(),
                vram_bytes: 17_095_983_104,
                driver_version: Some("32.0.32031.5009".to_owned()),
            },
            RawGpuAdapter {
                name: "Microsoft Basic Display Adapter".to_owned(),
                vram_bytes: 0,
                driver_version: None,
            },
        ];

        let (name, vram_gb, nvidia_driver, driver_version, has_multi) = pick_best_gpu(&adapters);
        assert_eq!(name, "AMD Radeon RX 9060 XT");
        assert!(vram_gb > 15.0, "expected >15 GB VRAM, got {vram_gb}");
        assert_eq!(nvidia_driver, None);
        assert_eq!(driver_version.as_deref(), Some("32.0.32031.5009"));
        assert!(has_multi);
    }

    #[test]
    fn hides_gpu_remediation_once_high_perf_preference_is_set() {
        let base = HardwareFacts {
            os: "windows".to_owned(),
            gpu_name: "AMD Radeon RX 9060 XT".to_owned(),
            gpu_vendor: "amd".to_owned(),
            vram_gb: 15.9,
            nvidia_driver: None,
            driver_version: Some("32.0.32031.5009".to_owned()),
            has_multiple_gpus: true,
            gpu_high_perf_set: Some(false),
            ram_gb: 15.2,
            free_disk_gb: 66.1,
            hags_enabled: None,
        };
        let r_unset = evaluate_checks(&base, &[], None, Some(r"C:\runtimes\larp.exe"));
        let gpu_unset = r_unset.checks.iter().find(|c| c.id == "gpu").unwrap();
        assert_eq!(gpu_unset.status, CheckStatus::Ok);
        assert_eq!(gpu_unset.detail_key, "system.detail.gpu_vendor");
        if cfg!(windows) {
            assert!(gpu_unset.remediation.is_some());
        }

        let mut set_facts = base;
        set_facts.gpu_high_perf_set = Some(true);
        let r_set = evaluate_checks(&set_facts, &[], None, Some(r"C:\runtimes\larp.exe"));
        let gpu_set = r_set.checks.iter().find(|c| c.id == "gpu").unwrap();
        assert_eq!(gpu_set.status, CheckStatus::Ok);
        assert_eq!(gpu_set.detail_key, "system.detail.gpu_high_perf_ok");
        assert!(gpu_set.remediation.is_none());
    }

    #[test]
    fn detects_known_conflicting_processes() {
        let procs = vec![
            "explorer.exe".to_owned(),
            "RTSS.exe".to_owned(),
            "ds4windows.exe".to_owned(),
        ];
        let found = detect_conflicts(&procs);
        assert_eq!(found, vec!["RivaTuner Statistics Server", "DS4Windows"]);
    }

    #[test]
    fn evaluates_low_ram_and_low_disk_as_warnings_and_bad() {
        let facts = HardwareFacts {
            os: "windows".to_owned(),
            gpu_name: "NVIDIA GeForce RTX 4070".to_owned(),
            gpu_vendor: "nvidia".to_owned(),
            vram_gb: 12.0,
            nvidia_driver: Some("551.23".to_owned()),
            driver_version: Some("551.23".to_owned()),
            has_multiple_gpus: false,
            gpu_high_perf_set: Some(false),
            ram_gb: 8.0,
            free_disk_gb: 5.0,
            hags_enabled: Some(false),
        };
        let report = evaluate_checks(&facts, &[], None, Some("C:/game/Title.exe"));
        assert_eq!(
            report.checks.iter().find(|c| c.id == "driver").unwrap().status,
            CheckStatus::Warn
        );
        assert_eq!(
            report.checks.iter().find(|c| c.id == "hags").unwrap().status,
            CheckStatus::Warn
        );
        assert_eq!(
            report.checks.iter().find(|c| c.id == "memory").unwrap().status,
            CheckStatus::Warn
        );
        assert_eq!(
            report.checks.iter().find(|c| c.id == "disk").unwrap().status,
            CheckStatus::Bad
        );
        assert!(report.issue_count >= 4);
    }
}
