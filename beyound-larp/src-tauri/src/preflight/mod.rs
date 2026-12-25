pub mod integrity;

use std::path::Path;
use std::process::Command;

use anyhow::{Context, Result, bail};
use serde::{Deserialize, Serialize};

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
    pub explanation: String,
    pub command_preview: String,
    pub requires_elevation: bool,
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct HealthCheck {
    pub id: String,
    pub title_key: String,
    pub status: CheckStatus,
    pub summary: String,
    pub detail: String,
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
    if c.is_empty() || d.len() < 4 || !c.chars().all(|ch| ch.is_ascii_digit()) || !d.chars().all(|ch| ch.is_ascii_digit()) {
        return None;
    }
    let major_prefix = c.chars().last()?.to_digit(10)?;
    let major_tail: u32 = d[..2].parse().ok()?;
    let minor: u32 = d[2..4].parse().ok()?;
    Some((major_prefix * 100 + major_tail, minor))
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
    if lower.contains("nvidia") || lower.contains("geforce") || lower.contains("rtx") || lower.contains("gtx") {
        "nvidia"
    } else if lower.contains("amd") || lower.contains("radeon") {
        "amd"
    } else if lower.contains("intel") || lower.contains("arc") {
        "intel"
    } else {
        "unknown"
    }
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
    checks.push(HealthCheck {
        id: "gpu".to_owned(),
        title_key: "system.check.gpu".to_owned(),
        status: gpu_status,
        summary: if facts.vram_gb > 0.0 {
            format!("{} ({:.1} GB VRAM)", facts.gpu_name, facts.vram_gb)
        } else {
            facts.gpu_name.clone()
        },
        detail: format!("Vendor: {}", facts.gpu_vendor),
        remediation: target_exe.filter(|_| cfg!(windows)).map(|exe| RemediationPlan {
            id: "set_gpu_high_perf".to_owned(),
            title: "Prefer discrete high-performance GPU".to_owned(),
            explanation: "Writes GpuPreference=2 for the selected executable under HKCU DirectX UserGpuPreferences.".to_owned(),
            command_preview: format!(
                "HKCU\\Software\\Microsoft\\DirectX\\UserGpuPreferences [{exe}] = GpuPreference=2;"
            ),
            requires_elevation: false,
        }),
    });

    // 2. NVIDIA driver check
    if facts.gpu_vendor == "nvidia" {
        let (status, summary, detail) = match facts.nvidia_driver.as_deref() {
            Some(ver) => {
                let parsed = ver
                    .split_once('.')
                    .and_then(|(maj, _)| maj.parse::<u32>().ok());
                if parsed.is_some_and(|m| m < 560) {
                    (
                        CheckStatus::Warn,
                        format!("NVIDIA {ver}"),
                        "Driver older than 560.xx may cause D3D12 shader crashes.".to_owned(),
                    )
                } else {
                    (
                        CheckStatus::Ok,
                        format!("NVIDIA {ver}"),
                        "Driver version meets baseline requirements.".to_owned(),
                    )
                }
            }
            None => (
                CheckStatus::Info,
                "NVIDIA driver version unavailable".to_owned(),
                "Could not read the Windows user-mode driver version.".to_owned(),
            ),
        };
        checks.push(HealthCheck {
            id: "driver".to_owned(),
            title_key: "system.check.driver".to_owned(),
            status,
            summary,
            detail,
            remediation: None,
        });
    }

    // 3. HAGS (Windows)
    if let Some(enabled) = facts.hags_enabled {
        checks.push(HealthCheck {
            id: "hags".to_owned(),
            title_key: "system.check.hags".to_owned(),
            status: if enabled { CheckStatus::Ok } else { CheckStatus::Warn },
            summary: if enabled { "Enabled".to_owned() } else { "Disabled".to_owned() },
            detail: if enabled {
                "Hardware-accelerated GPU scheduling is active (HwSchMode=2).".to_owned()
            } else {
                "Frame generation and low-latency scheduling work best with HAGS enabled (requires reboot).".to_owned()
            },
            remediation: if enabled || !cfg!(windows) {
                None
            } else {
                Some(RemediationPlan {
                    id: "enable_hags".to_owned(),
                    title: "Enable Hardware-accelerated GPU scheduling (HAGS)".to_owned(),
                    explanation: "Sets HKLM\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers\\HwSchMode = 2. A Windows restart is required.".to_owned(),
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
    checks.push(HealthCheck {
        id: "memory".to_owned(),
        title_key: "system.check.memory".to_owned(),
        status: ram_status,
        summary: if facts.ram_gb > 0.0 {
            format!("{:.1} GB RAM", facts.ram_gb)
        } else {
            "Unknown".to_owned()
        },
        detail: if ram_status == CheckStatus::Warn {
            "Less than 16 GB RAM detected. Close background apps and keep a healthy pagefile.".to_owned()
        } else {
            "System memory meets baseline requirements.".to_owned()
        },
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
    checks.push(HealthCheck {
        id: "disk".to_owned(),
        title_key: "system.check.disk".to_owned(),
        status: disk_status,
        summary: if facts.free_disk_gb > 0.0 {
            format!("{:.1} GB free", facts.free_disk_gb)
        } else {
            "Unknown".to_owned()
        },
        detail: "Available space on the workspace / shader cache volume.".to_owned(),
        remediation: None,
    });

    // 6. Conflicting overlays / remappers
    let conflicts = detect_conflicts(processes);
    checks.push(HealthCheck {
        id: "conflicts".to_owned(),
        title_key: "system.check.conflicts".to_owned(),
        status: if conflicts.is_empty() { CheckStatus::Ok } else { CheckStatus::Warn },
        summary: if conflicts.is_empty() {
            "None detected".to_owned()
        } else {
            conflicts.join(", ")
        },
        detail: if conflicts.is_empty() {
            "No known conflicting overlays or controller remappers are running.".to_owned()
        } else {
            "Overlays and remappers may conflict with D3D12 hooks or DualSense input.".to_owned()
        },
        remediation: None,
    });

    // 7. Game integrity (CYBERLEEK)
    let (int_status, int_summary, int_detail) = match last_integrity {
        Some(rep) if rep.passed => (
            CheckStatus::Ok,
            format!("Verified ({}/{}) · CYBERLEEK", rep.ok_files, rep.total_files),
            "All checked files matched SHA-256.".to_owned(),
        ),
        Some(rep) => (
            CheckStatus::Bad,
            format!("{} mismatch(es) · CYBERLEEK", rep.mismatches.len()),
            format!("Verified {}/{} files.", rep.ok_files, rep.total_files),
        ),
        None => (
            CheckStatus::Info,
            "Not verified yet · CYBERLEEK".to_owned(),
            "Run game integrity validation from System → Integrity.".to_owned(),
        ),
    };
    checks.push(HealthCheck {
        id: "integrity".to_owned(),
        title_key: "system.check.integrity".to_owned(),
        status: int_status,
        summary: int_summary,
        detail: int_detail,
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
    let facts = collect_hardware_facts(&paths.root);
    let processes = list_running_processes();
    let last_integrity = integrity::load_last_report(paths);
    evaluate_checks(&facts, &processes, last_integrity.as_ref(), target_exe)
}

pub fn apply_remediation(id: &str, target_exe: Option<&str>) -> Result<String> {
    match id {
        "enable_hags" => {
            #[cfg(windows)]
            {
                let script = "Set-ItemProperty -Path 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\GraphicsDrivers' -Name 'HwSchMode' -Value 2 -Type DWord -Force";
                run_elevated_powershell(script)?;
                Ok("HAGS enabled (HwSchMode=2). Restart Windows to apply.".to_owned())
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
                Ok(format!("High-performance GPU preference saved for {exe}."))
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
    cmd.args(["-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-Command", &outer]);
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

fn collect_hardware_facts(workspace_root: &Path) -> HardwareFacts {
    let (gpu_name, vram_gb, nvidia_driver) = probe_gpu();
    let gpu_vendor = classify_gpu_vendor(&gpu_name).to_owned();
    HardwareFacts {
        os: std::env::consts::OS.to_owned(),
        gpu_name,
        gpu_vendor,
        vram_gb,
        nvidia_driver,
        ram_gb: probe_ram_gb(),
        free_disk_gb: probe_free_disk_gb(workspace_root),
        hags_enabled: probe_hags(),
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
        if unsafe { RegOpenKeyExW(HKEY_LOCAL_MACHINE, subkey.as_ptr(), 0, KEY_READ, &mut hkey) } != 0 {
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
        if status == 0 {
            Some(data == 2)
        } else {
            None
        }
    }
    #[cfg(not(windows))]
    {
        None
    }
}

fn probe_gpu() -> (String, f64, Option<String>) {
    #[cfg(windows)]
    {
        let mut cmd = Command::new(platform::find_windows_powershell());
        cmd.args([
            "-NoLogo",
            "-NoProfile",
            "-NonInteractive",
            "-Command",
            "Get-CimInstance Win32_VideoController | Select-Object Name,AdapterRAM,DriverVersion | ConvertTo-Json -Compress",
        ]);
        platform::configure_child_window(&mut cmd, true);
        if let Ok(out) = cmd.output()
            && out.status.success()
            && let Ok(val) = serde_json::from_slice::<serde_json::Value>(&out.stdout)
        {
            let items: Vec<&serde_json::Value> = match &val {
                serde_json::Value::Array(arr) => arr.iter().collect(),
                obj @ serde_json::Value::Object(_) => vec![obj],
                _ => Vec::new(),
            };
            let best = items
                .into_iter()
                .filter(|v| {
                    let n = v.get("Name").and_then(serde_json::Value::as_str).unwrap_or("");
                    !n.to_ascii_lowercase().contains("basic display")
                })
                .max_by_key(|v| v.get("AdapterRAM").and_then(serde_json::Value::as_u64).unwrap_or(0));
            if let Some(gpu) = best {
                let name = gpu
                    .get("Name")
                    .and_then(serde_json::Value::as_str)
                    .unwrap_or("Unknown")
                    .to_owned();
                let vram_gb = gpu
                    .get("AdapterRAM")
                    .and_then(serde_json::Value::as_u64)
                    .unwrap_or(0) as f64
                    / (1u64 << 30) as f64;
                let driver = gpu
                    .get("DriverVersion")
                    .and_then(serde_json::Value::as_str)
                    .and_then(parse_nvidia_driver_version)
                    .map(|(maj, min)| format!("{maj}.{min:02}"));
                return (name, vram_gb, driver);
            }
        }
        ("Unknown".to_owned(), 0.0, None)
    }
    #[cfg(not(windows))]
    {
        ("Unknown".to_owned(), 0.0, None)
    }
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
            ram_gb: 8.0,
            free_disk_gb: 5.0,
            hags_enabled: Some(false),
        };
        let report = evaluate_checks(&facts, &[], None, Some("C:/game/Title.exe"));
        assert_eq!(report.checks.iter().find(|c| c.id == "driver").unwrap().status, CheckStatus::Warn);
        assert_eq!(report.checks.iter().find(|c| c.id == "hags").unwrap().status, CheckStatus::Warn);
        assert_eq!(report.checks.iter().find(|c| c.id == "memory").unwrap().status, CheckStatus::Warn);
        assert_eq!(report.checks.iter().find(|c| c.id == "disk").unwrap().status, CheckStatus::Bad);
        assert!(report.issue_count >= 4);
    }
}
