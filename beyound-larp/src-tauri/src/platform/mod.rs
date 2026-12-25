use std::path::{Path, PathBuf};
use std::process::Command;

use anyhow::{Context, Result};

pub fn create_dir_link(link: &Path, target: &Path) -> Result<()> {
    #[cfg(windows)]
    {
        junction::create(target, link).with_context(|| {
            format!(
                "creating NTFS junction {} -> {}",
                link.display(),
                target.display()
            )
        })
    }
    #[cfg(unix)]
    {
        std::os::unix::fs::symlink(target, link).with_context(|| {
            format!(
                "creating symlink {} -> {}",
                link.display(),
                target.display()
            )
        })
    }
}

pub fn is_dir_link(path: &Path) -> bool {
    #[cfg(windows)]
    {
        junction::exists(path).unwrap_or(false)
    }
    #[cfg(unix)]
    {
        std::fs::symlink_metadata(path)
            .map(|m| m.file_type().is_symlink())
            .unwrap_or(false)
    }
}

pub fn read_dir_link_target(path: &Path) -> Option<PathBuf> {
    #[cfg(windows)]
    {
        junction::get_target(path).ok()
    }
    #[cfg(unix)]
    {
        std::fs::read_link(path).ok()
    }
}

pub fn remove_dir_link(path: &Path) -> Result<()> {
    #[cfg(windows)]
    {
        junction::delete(path)
            .with_context(|| format!("removing NTFS junction {}", path.display()))?;
        std::fs::remove_dir(path)
            .with_context(|| format!("removing empty junction directory {}", path.display()))
    }
    #[cfg(unix)]
    {
        std::fs::remove_file(path).with_context(|| format!("removing symlink {}", path.display()))
    }
}

pub fn find_pwsh() -> Option<PathBuf> {
    #[cfg(windows)]
    {
        if let Some(p) = find_in_path("pwsh.exe") {
            return Some(p);
        }
        if let Some(pf) = std::env::var_os("ProgramFiles") {
            let candidate = PathBuf::from(pf)
                .join("PowerShell")
                .join("7")
                .join("pwsh.exe");
            if candidate.is_file() {
                return Some(candidate);
            }
        }
        if let Some(local) = std::env::var_os("LOCALAPPDATA") {
            let candidate = PathBuf::from(local)
                .join("Microsoft")
                .join("WindowsApps")
                .join("pwsh.exe");
            if candidate.is_file() {
                return Some(candidate);
            }
        }
        None
    }
    #[cfg(not(windows))]
    {
        find_in_path("pwsh")
    }
}

pub fn find_windows_powershell() -> PathBuf {
    #[cfg(windows)]
    {
        let sys_root = std::env::var_os("SystemRoot")
            .map(PathBuf::from)
            .unwrap_or_else(|| PathBuf::from(r"C:\Windows"));
        sys_root
            .join("System32")
            .join("WindowsPowerShell")
            .join("v1.0")
            .join("powershell.exe")
    }
    #[cfg(not(windows))]
    {
        PathBuf::from("powershell.exe")
    }
}

pub fn find_in_path(binary: &str) -> Option<PathBuf> {
    let paths = std::env::var_os("PATH")?;
    for dir in std::env::split_paths(&paths) {
        let candidate = dir.join(binary);
        if candidate.is_file() {
            return Some(candidate);
        }
    }
    None
}

pub fn request_graceful_close(pid: u32) -> bool {
    #[cfg(windows)]
    {
        use windows_sys::Win32::Foundation::{HWND, LPARAM};
        use windows_sys::Win32::UI::WindowsAndMessaging::{
            EnumWindows, GetWindowThreadProcessId, PostMessageW, WM_CLOSE,
        };

        struct CloseCtx {
            pid: u32,
            posted: bool,
        }

        unsafe extern "system" fn enum_proc(hwnd: HWND, lparam: LPARAM) -> i32 {
            let ctx = unsafe { &mut *(lparam as *mut CloseCtx) };
            let mut win_pid: u32 = 0;
            unsafe {
                GetWindowThreadProcessId(hwnd, &mut win_pid);
            }
            if win_pid == ctx.pid {
                let res = unsafe { PostMessageW(hwnd, WM_CLOSE, 0, 0) };
                if res != 0 {
                    ctx.posted = true;
                }
            }
            1
        }

        let mut ctx = CloseCtx { pid, posted: false };
        unsafe {
            EnumWindows(Some(enum_proc), (&mut ctx as *mut CloseCtx) as LPARAM);
        }
        ctx.posted
    }
    #[cfg(unix)]
    {
        let Ok(raw_pid) = i32::try_from(pid) else {
            return false;
        };
        unsafe { libc::kill(raw_pid, libc::SIGTERM) == 0 }
    }
}

pub fn request_graceful_close_tree(pid: u32) -> bool {
    #[cfg(windows)]
    {
        let mut cmd = Command::new("taskkill.exe");
        cmd.args(["/PID", &pid.to_string(), "/T"]);
        configure_child_window(&mut cmd, true);
        let tree_ok = cmd.status().is_ok_and(|s| s.success());
        let win_ok = request_graceful_close(pid);
        tree_ok || win_ok
    }
    #[cfg(unix)]
    {
        let Ok(raw_pid) = i32::try_from(pid) else {
            return false;
        };
        let group_ok = unsafe { libc::kill(-raw_pid, libc::SIGTERM) == 0 };
        let pid_ok = unsafe { libc::kill(raw_pid, libc::SIGTERM) == 0 };
        group_ok || pid_ok
    }
}

pub fn terminate_process_tree(pid: u32) {
    #[cfg(windows)]
    {
        let mut cmd = Command::new("taskkill.exe");
        cmd.args(["/PID", &pid.to_string(), "/T", "/F"]);
        configure_child_window(&mut cmd, true);
        let _ = cmd.status();
    }
    #[cfg(unix)]
    {
        if let Ok(raw_pid) = i32::try_from(pid) {
            unsafe {
                let _ = libc::kill(-raw_pid, libc::SIGKILL);
                let _ = libc::kill(raw_pid, libc::SIGKILL);
            }
        }
    }
}

pub fn reveal_path(path: &Path) -> Result<()> {
    #[cfg(windows)]
    {
        Command::new("explorer.exe")
            .arg(path)
            .spawn()
            .with_context(|| format!("opening Explorer for {}", path.display()))?;
        Ok(())
    }
    #[cfg(target_os = "macos")]
    {
        Command::new("open")
            .arg(path)
            .spawn()
            .with_context(|| format!("opening Finder for {}", path.display()))?;
        Ok(())
    }
    #[cfg(all(unix, not(target_os = "macos")))]
    {
        Command::new("xdg-open")
            .arg(path)
            .spawn()
            .with_context(|| format!("opening xdg-open for {}", path.display()))?;
        Ok(())
    }
}

pub fn strip_verbatim_prefix(path: &Path) -> PathBuf {
    let raw = path.to_string_lossy();
    if let Some(rest) = raw
        .strip_prefix(r"\\?\UNC\")
        .or_else(|| raw.strip_prefix(r"\\?\unc\"))
    {
        return PathBuf::from(format!(r"\\{rest}"));
    }
    if let Some(rest) = raw.strip_prefix(r"\\?\") {
        return PathBuf::from(rest);
    }
    path.to_path_buf()
}

pub fn configure_child_window(cmd: &mut Command, hidden: bool) {
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        if hidden {
            cmd.creation_flags(0x0800_0000); // CREATE_NO_WINDOW
        }
    }
    #[cfg(not(windows))]
    {
        let _ = (cmd, hidden);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn strips_windows_verbatim_prefixes() {
        assert_eq!(
            strip_verbatim_prefix(Path::new(r"\\?\C:\foo\bar")),
            PathBuf::from(r"C:\foo\bar")
        );
        assert_eq!(
            strip_verbatim_prefix(Path::new(r"\\?\UNC\srv\share\a")),
            PathBuf::from(r"\\srv\share\a")
        );
        assert_eq!(
            strip_verbatim_prefix(Path::new(r"C:\normal\path")),
            PathBuf::from(r"C:\normal\path")
        );
    }
}
