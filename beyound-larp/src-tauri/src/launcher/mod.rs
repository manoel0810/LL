pub mod shaders;

use std::collections::BTreeMap;
use std::fs::{self, OpenOptions};
use std::io::{BufRead, BufReader, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::sync::{Arc, Mutex};
use std::thread;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

use anyhow::{Context, Result, bail, ensure};
use regex::Regex;
use serde::Serialize;

use crate::catalog::{LaunchStrategyV2, OptionTargetV2, RuntimeManifestV2};
use crate::isolation::ProvisionedEnvironment;
use crate::platform;
use crate::workspace::resolve_game_executable;

const CLOSE_GRACE: Duration = Duration::from_secs(4);
const MAX_USER_ENV_BYTES: u64 = 64 * 1024;

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LaunchPlan {
    pub runtime_id: String,
    pub mode: String,
    pub program: PathBuf,
    pub args: Vec<String>,
    pub working_dir: PathBuf,
    pub clear_env_prefixes: Vec<String>,
    pub env: BTreeMap<String, String>,
    pub hidden_window: bool,
    pub ignored_user_env_lines: Vec<usize>,
}

pub fn plan_launch(
    manifest: &RuntimeManifestV2,
    install_root: &Path,
    env_dirs: &ProvisionedEnvironment,
    game_dir: &Path,
    use_fallback: bool,
    option_values: &BTreeMap<String, String>,
) -> Result<LaunchPlan> {
    let strategy = if use_fallback {
        manifest
            .launch
            .fallback
            .as_ref()
            .unwrap_or(&manifest.launch.primary)
    } else {
        &manifest.launch.primary
    };

    let game_exe = resolve_game_executable(game_dir);
    let mut effective_opts = BTreeMap::new();
    for opt in &manifest.config.options {
        if let Some(val) = option_values.get(&opt.id) {
            effective_opts.insert(opt.id.clone(), val.clone());
        } else if let Some(default) = &opt.default {
            let text = match default {
                serde_json::Value::String(s) => s.clone(),
                serde_json::Value::Bool(b) => b.to_string(),
                other => other.to_string(),
            };
            effective_opts.insert(opt.id.clone(), text);
        }
    }

    let expand = |raw: &str| -> String {
        let mut out = raw
            .replace("{installDir}", &trim_path(install_root))
            .replace("{gameDir}", &trim_path(game_dir))
            .replace("{gameExe}", &game_exe.to_string_lossy())
            .replace("{dataDir}", &trim_path(&env_dirs.data_dir))
            .replace("{cacheDir}", &trim_path(&env_dirs.cache_dir))
            .replace("{logsDir}", &trim_path(&env_dirs.logs_dir));
        for (id, val) in &effective_opts {
            out = out.replace(&format!("{{opt:{id}}}"), val);
        }
        out
    };

    match strategy {
        LaunchStrategyV2::DelegateLauncher {
            executable,
            working_dir,
            ..
        } => {
            let program = resolve_inside(install_root, executable)?;
            let wd = PathBuf::from(expand(working_dir));
            Ok(LaunchPlan {
                runtime_id: manifest.id.clone(),
                mode: "delegate-launcher".to_owned(),
                program,
                args: Vec::new(),
                working_dir: wd,
                clear_env_prefixes: Vec::new(),
                env: BTreeMap::new(),
                hidden_window: false,
                ignored_user_env_lines: Vec::new(),
            })
        }
        LaunchStrategyV2::DirectCli {
            executable,
            executable_candidates,
            working_dir,
            args,
            clear_env_prefixes,
            user_env_file,
            env,
        } => {
            let mut candidates: Vec<&str> = Vec::new();
            if let Some(exe) = executable.as_deref() {
                candidates.push(exe);
            }
            for cand in executable_candidates {
                candidates.push(cand.as_str());
            }
            let program = candidates
                .iter()
                .find_map(|rel| resolve_inside(install_root, rel).ok())
                .with_context(|| {
                    format!(
                        "could not find executable ({}) inside {}",
                        candidates.join(", "),
                        install_root.display()
                    )
                })?;

            let mut final_args: Vec<String> = args.iter().map(|a| expand(a)).collect();
            let mut final_env: BTreeMap<String, String> = env
                .iter()
                .map(|(k, v)| (k.clone(), expand(v)))
                .collect();

            for opt in &manifest.config.options {
                let Some(val) = effective_opts.get(&opt.id) else {
                    continue;
                };
                match &opt.target {
                    OptionTargetV2::Template | OptionTargetV2::Ini { .. } => {}
                    OptionTargetV2::CliFlag { flag } => {
                        if !val.trim().is_empty() {
                            final_args.push(flag.clone());
                            final_args.push(val.clone());
                        }
                    }
                    OptionTargetV2::Env {
                        key,
                        true_value,
                        false_value,
                    } => {
                        let mapped = if opt.option_type.eq_ignore_ascii_case("bool") {
                            if val == "true" || val == "1" {
                                true_value.clone().unwrap_or_else(|| "1".to_owned())
                            } else {
                                false_value.clone().unwrap_or_else(|| "0".to_owned())
                            }
                        } else {
                            val.clone()
                        };
                        final_env.insert(key.clone(), mapped);
                    }
                }
            }

            let mut ignored_user_env_lines = Vec::new();
            if let Some(env_file_rel) = user_env_file.as_deref()
                && let Ok(env_path) = resolve_inside(install_root, env_file_rel)
                && let Ok(meta) = fs::metadata(&env_path)
                && meta.len() <= MAX_USER_ENV_BYTES
                && let Ok(text) = fs::read_to_string(&env_path)
            {
                let (vars, ignored) = parse_user_env(&text);
                for (k, v) in vars {
                    final_env.insert(k, v);
                }
                ignored_user_env_lines = ignored;
            }

            // Managed folders always win over user.env overrides.
            final_env.insert("LARP_DATA_DIR".to_owned(), trim_path(&env_dirs.data_dir));
            final_env.insert("LARP_CACHE_DIR".to_owned(), trim_path(&env_dirs.cache_dir));

            Ok(LaunchPlan {
                runtime_id: manifest.id.clone(),
                mode: "direct-cli".to_owned(),
                program,
                args: final_args,
                working_dir: PathBuf::from(expand(working_dir)),
                clear_env_prefixes: clear_env_prefixes.clone(),
                env: final_env,
                hidden_window: true,
                ignored_user_env_lines,
            })
        }
        LaunchStrategyV2::Script {
            script,
            shell,
            working_dir,
            args,
        } => {
            let script_path = resolve_inside(install_root, script)?;
            let (program, mut final_args) = match shell.to_ascii_lowercase().as_str() {
                "pwsh" => {
                    let exe = platform::find_pwsh().context(
                        "PowerShell 7 (pwsh) is required to launch this runtime",
                    )?;
                    (
                        exe,
                        vec![
                            "-NoLogo".to_owned(),
                            "-NoProfile".to_owned(),
                            "-NonInteractive".to_owned(),
                            "-ExecutionPolicy".to_owned(),
                            "Bypass".to_owned(),
                            "-File".to_owned(),
                            script_path.to_string_lossy().to_string(),
                        ],
                    )
                }
                "powershell" => (
                    platform::find_windows_powershell(),
                    vec![
                        "-NoLogo".to_owned(),
                        "-NoProfile".to_owned(),
                        "-NonInteractive".to_owned(),
                        "-ExecutionPolicy".to_owned(),
                        "Bypass".to_owned(),
                        "-File".to_owned(),
                        script_path.to_string_lossy().to_string(),
                    ],
                ),
                "sh" => (
                    PathBuf::from("/bin/sh"),
                    vec![script_path.to_string_lossy().to_string()],
                ),
                other => bail!("unsupported script shell '{other}'"),
            };

            for arg in args {
                final_args.push(expand(arg));
            }

            Ok(LaunchPlan {
                runtime_id: manifest.id.clone(),
                mode: "script".to_owned(),
                program,
                args: final_args,
                working_dir: PathBuf::from(expand(working_dir)),
                clear_env_prefixes: Vec::new(),
                env: BTreeMap::new(),
                hidden_window: true,
                ignored_user_env_lines: Vec::new(),
            })
        }
    }
}

pub(crate) fn resolve_inside(root: &Path, relative: &str) -> Result<PathBuf> {
    let rel_path = Path::new(relative);
    ensure!(
        !rel_path.is_absolute(),
        "relative path required, got '{}'",
        relative
    );
    let root_canon = fs::canonicalize(root)
        .with_context(|| format!("canonicalizing install root {}", root.display()))?;
    let joined = root_canon.join(rel_path);
    let target_canon = fs::canonicalize(&joined)
        .with_context(|| format!("resolving {}", joined.display()))?;
    ensure!(
        target_canon.starts_with(&root_canon),
        "path '{}' escapes install root",
        relative
    );
    ensure!(target_canon.is_file(), "'{}' is not a file", relative);
    Ok(platform::strip_verbatim_prefix(&target_canon))
}

pub(crate) fn trim_path(path: &Path) -> String {
    let clean = platform::strip_verbatim_prefix(path);
    let s = clean.to_string_lossy();
    let trimmed = s.trim_end_matches(['/', '\\']);
    if trimmed.len() == 2 && trimmed.ends_with(':') {
        s.to_string()
    } else {
        trimmed.to_owned()
    }
}

pub fn parse_user_env(text: &str) -> (BTreeMap<String, String>, Vec<usize>) {
    let key_re = Regex::new(r"^LARP_[A-Z0-9_]{1,64}$").expect("valid regex");
    let mut vars = BTreeMap::new();
    let mut ignored = Vec::new();
    for (idx, raw_line) in text.lines().enumerate() {
        let mut line = raw_line.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        if let Some(rest) = line.strip_prefix("export ") {
            line = rest.trim_start();
        }
        let Some((k, v)) = line.split_once('=') else {
            ignored.push(idx + 1);
            continue;
        };
        let key = k.trim();
        if !key_re.is_match(key) || key == "LARP_DATA_DIR" || key == "LARP_CACHE_DIR" {
            ignored.push(idx + 1);
            continue;
        }
        let value = v.trim();
        let unquoted = if value.len() >= 2
            && ((value.starts_with('"') && value.ends_with('"'))
                || (value.starts_with('\'') && value.ends_with('\'')))
        {
            &value[1..value.len() - 1]
        } else {
            value
        };
        vars.insert(key.to_owned(), unquoted.to_owned());
    }
    (vars, ignored)
}

#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct LogEntry {
    pub timestamp_ms: u64,
    pub stream: String,
    pub line: String,
}

#[derive(Debug, Clone, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct SessionSnapshot {
    pub active: bool,
    pub runtime_id: Option<String>,
    pub mode: Option<String>,
    pub pid: Option<u32>,
    pub log_path: Option<String>,
    pub last_exit_code: Option<i32>,
}

struct ActiveSession {
    child: Arc<Mutex<Child>>,
    snapshot: SessionSnapshot,
}

#[derive(Clone, Default)]
pub struct SessionManager {
    inner: Arc<Mutex<Option<ActiveSession>>>,
    last_snapshot: Arc<Mutex<SessionSnapshot>>,
}

impl SessionManager {
    pub fn snapshot(&self) -> SessionSnapshot {
        self.last_snapshot.lock().expect("lock").clone()
    }

    pub fn start(
        &self,
        plan: &LaunchPlan,
        log_dir: &Path,
        emit_log: Arc<dyn Fn(LogEntry) + Send + Sync>,
        emit_state: Arc<dyn Fn(SessionSnapshot) + Send + Sync>,
    ) -> Result<SessionSnapshot> {
        self.start_with_exit(plan, log_dir, emit_log, emit_state, None)
    }

    pub fn start_with_exit(
        &self,
        plan: &LaunchPlan,
        log_dir: &Path,
        emit_log: Arc<dyn Fn(LogEntry) + Send + Sync>,
        emit_state: Arc<dyn Fn(SessionSnapshot) + Send + Sync>,
        on_exit: Option<Arc<dyn Fn(Option<i32>) + Send + Sync>>,
    ) -> Result<SessionSnapshot> {
        let mut guard = self.inner.lock().expect("lock");
        if guard.is_some() {
            bail!("a session is already running");
        }

        fs::create_dir_all(log_dir)?;
        let log_path = log_dir.join("play.log");
        let log_file = Arc::new(Mutex::new(
            OpenOptions::new()
                .create(true)
                .append(true)
                .open(&log_path)
                .with_context(|| format!("opening log file {}", log_path.display()))?,
        ));

        let mut cmd = Command::new(&plan.program);
        cmd.args(&plan.args)
            .current_dir(&plan.working_dir)
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped());

        platform::configure_child_window(&mut cmd, plan.hidden_window);

        if !plan.clear_env_prefixes.is_empty() {
            for (k, _) in std::env::vars_os() {
                let upper = k.to_string_lossy().to_ascii_uppercase();
                if plan
                    .clear_env_prefixes
                    .iter()
                    .any(|p| upper.starts_with(&p.to_ascii_uppercase()))
                {
                    cmd.env_remove(k);
                }
            }
        }
        for (k, v) in &plan.env {
            cmd.env(k, v);
        }

        let mut child = cmd
            .spawn()
            .with_context(|| format!("spawning {}", plan.program.display()))?;
        let pid = child.id();

        let stdout = child.stdout.take();
        let stderr = child.stderr.take();
        let child_arc = Arc::new(Mutex::new(child));

        let snapshot = SessionSnapshot {
            active: true,
            runtime_id: Some(plan.runtime_id.clone()),
            mode: Some(plan.mode.clone()),
            pid: Some(pid),
            log_path: Some(log_path.to_string_lossy().to_string()),
            last_exit_code: None,
        };

        *guard = Some(ActiveSession {
            child: Arc::clone(&child_arc),
            snapshot: snapshot.clone(),
        });
        *self.last_snapshot.lock().expect("lock") = snapshot.clone();
        drop(guard);

        emit_state(snapshot.clone());
        push_log(
            &log_file,
            &*emit_log,
            "system",
            format!(
                "[Beyound Larp] Started {} (mode={}, pid={})",
                plan.program.display(),
                plan.mode,
                pid
            ),
        );

        if let Some(out) = stdout {
            let log_file_c = Arc::clone(&log_file);
            let emit_c = Arc::clone(&emit_log);
            thread::spawn(move || {
                for line in BufReader::new(out).lines().map_while(Result::ok) {
                    push_log(&log_file_c, &*emit_c, "stdout", line);
                }
            });
        }
        if let Some(err) = stderr {
            let log_file_c = Arc::clone(&log_file);
            let emit_c = Arc::clone(&emit_log);
            thread::spawn(move || {
                for line in BufReader::new(err).lines().map_while(Result::ok) {
                    push_log(&log_file_c, &*emit_c, "stderr", line);
                }
            });
        }

        let inner_c = Arc::clone(&self.inner);
        let last_c = Arc::clone(&self.last_snapshot);
        let log_file_w = Arc::clone(&log_file);
        let emit_log_w = Arc::clone(&emit_log);
        let emit_state_w = Arc::clone(&emit_state);
        thread::spawn(move || {
            let code = loop {
                let status = child_arc.lock().expect("lock").try_wait();
                match status {
                    Ok(Some(exit)) => break exit.code(),
                    Ok(None) => thread::sleep(Duration::from_millis(120)),
                    Err(_) => break None,
                }
            };
            push_log(
                &log_file_w,
                &*emit_log_w,
                "system",
                format!("[Beyound Larp] Process exited (code={code:?})"),
            );
            let mut active = inner_c.lock().expect("lock");
            let mut final_snap = active
                .take()
                .map(|s| s.snapshot)
                .unwrap_or_default();
            final_snap.active = false;
            final_snap.pid = None;
            final_snap.last_exit_code = code;
            *last_c.lock().expect("lock") = final_snap.clone();
            emit_state_w(final_snap);
            if let Some(cb) = on_exit {
                cb(code);
            }
        });

        Ok(snapshot)
    }

    pub fn stop(&self) -> Result<()> {
        let child_arc = {
            let guard = self.inner.lock().expect("lock");
            let Some(active) = guard.as_ref() else {
                return Ok(());
            };
            Arc::clone(&active.child)
        };

        let pid = child_arc.lock().expect("lock").id();
        let closed_gracefully = platform::request_graceful_close_tree(pid);
        let deadline = Instant::now()
            + if closed_gracefully {
                CLOSE_GRACE
            } else {
                Duration::ZERO
            };

        while Instant::now() < deadline {
            if child_arc.lock().expect("lock").try_wait()?.is_some() {
                // Ensure any detached descendants spawned by scripts/launchers are cleaned up.
                platform::terminate_process_tree(pid);
                return Ok(());
            }
            thread::sleep(Duration::from_millis(100));
        }

        platform::terminate_process_tree(pid);
        let mut child = child_arc.lock().expect("lock");
        if child.try_wait()?.is_none() {
            let _ = child.kill();
            let _ = child.wait();
        }
        Ok(())
    }
}

fn push_log(
    log_file: &Arc<Mutex<fs::File>>,
    emit_log: &(dyn Fn(LogEntry) + Send + Sync),
    stream: &str,
    line: String,
) {
    if let Ok(mut f) = log_file.lock() {
        let _ = writeln!(f, "[{stream}] {line}");
    }
    let timestamp_ms = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as u64)
        .unwrap_or(0);
    emit_log(LogEntry {
        timestamp_ms,
        stream: stream.to_owned(),
        line,
    });
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::{default_catalog_dir, load_catalog_from_dir};
    use crate::isolation::provision_environment;
    use crate::workspace::{SaveMode, WorkspacePaths};

    fn temp_dir(label: &str) -> PathBuf {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let path = std::env::temp_dir().join(format!("beyound-larp-launch-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn plans_delegate_and_fallback_for_vodka() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).expect("catalog");
        let vodka = &catalog.iter().find(|r| r.manifest.id == "vodka").expect("vodka").manifest;

        let ws_root = temp_dir("ws-vodka");
        let install = temp_dir("inst-vodka");
        let game = temp_dir("game-vodka");
        fs::write(install.join("vodka-launcher.exe"), b"").expect("launcher");
        fs::write(install.join("vodka.exe"), b"").expect("exe");
        fs::write(game.join("Title.exe"), b"").expect("game");

        let env = provision_environment(&WorkspacePaths::from_root(ws_root.clone()), vodka, SaveMode::Isolated)
            .expect("env");

        let primary = plan_launch(vodka, &install, &env, &game, false, &BTreeMap::new()).expect("primary");
        assert_eq!(primary.mode, "delegate-launcher");
        assert!(!primary.hidden_window);
        assert!(primary.program.ends_with("vodka-launcher.exe"));

        let fallback = plan_launch(vodka, &install, &env, &game, true, &BTreeMap::new()).expect("fallback");
        assert_eq!(fallback.mode, "direct-cli");
        assert!(fallback.hidden_window);
        assert!(fallback.program.ends_with("vodka.exe"));
        assert_eq!(fallback.clear_env_prefixes, vec!["LARP_", "VODKA_"]);
        assert!(fallback.env.contains_key("LARP_DATA_DIR"));

        let _ = fs::remove_dir_all(&ws_root);
        let _ = fs::remove_dir_all(&install);
        let _ = fs::remove_dir_all(&game);
    }

    #[test]
    fn plans_direct_cli_with_options_and_user_env_filtering() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).expect("catalog");
        let larpcity = &catalog.iter().find(|r| r.manifest.id == "larpcity").expect("larpcity").manifest;

        let ws_root = temp_dir("ws-lc");
        let install = temp_dir("inst-lc");
        let game = temp_dir("game-lc");
        fs::create_dir_all(install.join("bin")).expect("bin");
        fs::write(install.join("bin").join("larp.exe"), b"").expect("larp");
        fs::write(
            install.join("user.env"),
            "# comment\nLARP_CUSTOM=hello\nPATH=/evil\nLARP_DATA_DIR=/override\nexport LARP_EXPORTED=\"1\"\n",
        )
        .expect("user.env");
        fs::write(game.join("Title.exe"), b"").expect("game");

        let env = provision_environment(&WorkspacePaths::from_root(ws_root.clone()), larpcity, SaveMode::Isolated)
            .expect("env");
        let mut opts = BTreeMap::new();
        opts.insert("console".to_owned(), "series-s".to_owned());
        opts.insert("card_budget".to_owned(), "12288".to_owned());
        opts.insert("no_tearing".to_owned(), "true".to_owned());

        let plan = plan_launch(larpcity, &install, &env, &game, false, &opts).expect("plan");
        assert_eq!(plan.mode, "direct-cli");
        assert!(plan.args.contains(&"series-s".to_owned()));
        assert!(plan.args.windows(2).any(|w| w == ["--card-budget", "12288"]));
        assert_eq!(plan.env.get("LARP_NO_TEARING").map(String::as_str), Some("1"));
        assert_eq!(plan.env.get("LARP_CUSTOM").map(String::as_str), Some("hello"));
        assert_eq!(plan.env.get("LARP_EXPORTED").map(String::as_str), Some("1"));
        assert!(!plan.env.contains_key("PATH"));
        assert_ne!(plan.env.get("LARP_DATA_DIR").map(String::as_str), Some("/override"));
        assert_eq!(plan.ignored_user_env_lines, vec![3, 4]);

        let _ = fs::remove_dir_all(&ws_root);
        let _ = fs::remove_dir_all(&install);
        let _ = fs::remove_dir_all(&game);
    }

    #[test]
    fn blocks_path_traversal_in_manifest_executable() {
        let mut catalog = load_catalog_from_dir(&default_catalog_dir()).expect("catalog");
        let vodka = catalog.iter_mut().find(|r| r.manifest.id == "vodka").expect("vodka");
        if let LaunchStrategyV2::DelegateLauncher { executable, .. } = &mut vodka.manifest.launch.primary {
            *executable = "../../windows/system32/cmd.exe".to_owned();
        }
        let ws_root = temp_dir("ws-trav");
        let install = temp_dir("inst-trav");
        let game = temp_dir("game-trav");
        let env = provision_environment(&WorkspacePaths::from_root(ws_root.clone()), &vodka.manifest, SaveMode::Isolated)
            .expect("env");

        let err = plan_launch(&vodka.manifest, &install, &env, &game, false, &BTreeMap::new())
            .expect_err("must block traversal");
        assert!(
            err.to_string().contains("escapes") || err.to_string().contains("resolving"),
            "{err}"
        );

        let _ = fs::remove_dir_all(&ws_root);
        let _ = fs::remove_dir_all(&install);
        let _ = fs::remove_dir_all(&game);
    }

    #[test]
    fn script_and_direct_cli_plans_never_emit_verbatim_prefix() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).expect("catalog");
        let ws_root = temp_dir("ws-verb");
        let game = temp_dir("game-verb");
        fs::write(game.join("Title.exe"), b"").expect("touch Title.exe");

        // victory-bogdy (script mode)
        let bogdy = &catalog
            .iter()
            .find(|r| r.manifest.id == "victory-bogdy")
            .expect("victory-bogdy")
            .manifest;
        let bogdy_install = temp_dir("inst-bogdy-verb");
        fs::create_dir_all(bogdy_install.join("scripts")).expect("mkdir scripts");
        fs::write(bogdy_install.join("scripts").join("PLAY_AMD.ps1"), b"").expect("touch ps1");
        let bogdy_env = provision_environment(
            &WorkspacePaths::from_root(ws_root.clone()),
            bogdy,
            SaveMode::Isolated,
        )
        .expect("bogdy env");

        if let Ok(plan) = plan_launch(bogdy, &bogdy_install, &bogdy_env, &game, false, &BTreeMap::new()) {
            assert!(!plan.program.to_string_lossy().contains(r"\\?\"));
            assert!(!plan.working_dir.to_string_lossy().contains(r"\\?\"));
            for arg in &plan.args {
                assert!(!arg.contains(r"\\?\"), "unexpected verbatim prefix in arg: {arg}");
            }
            for val in plan.env.values() {
                assert!(!val.contains(r"\\?\"), "unexpected verbatim prefix in env: {val}");
            }
        } else {
            // Even when pwsh is absent on the test host, resolve_inside must strip \\?\
            let resolved = resolve_inside(&bogdy_install, "scripts/PLAY_AMD.ps1").expect("resolve");
            assert!(!resolved.to_string_lossy().contains(r"\\?\"));
        }

        // larpcity (direct-cli mode)
        let larpcity = &catalog
            .iter()
            .find(|r| r.manifest.id == "larpcity")
            .expect("larpcity")
            .manifest;
        let lc_install = temp_dir("inst-lc-verb");
        fs::create_dir_all(lc_install.join("bin")).expect("mkdir bin");
        fs::write(lc_install.join("bin").join("larp.exe"), b"").expect("touch larp.exe");
        let lc_env = provision_environment(
            &WorkspacePaths::from_root(ws_root.clone()),
            larpcity,
            SaveMode::Isolated,
        )
        .expect("lc env");

        let lc_plan =
            plan_launch(larpcity, &lc_install, &lc_env, &game, false, &BTreeMap::new()).expect("plan");
        assert!(!lc_plan.program.to_string_lossy().contains(r"\\?\"));
        assert!(!lc_plan.working_dir.to_string_lossy().contains(r"\\?\"));
        for arg in &lc_plan.args {
            assert!(!arg.contains(r"\\?\"), "unexpected verbatim prefix in arg: {arg}");
        }
        for val in lc_plan.env.values() {
            assert!(!val.contains(r"\\?\"), "unexpected verbatim prefix in env: {val}");
        }

        let _ = fs::remove_dir_all(&ws_root);
        let _ = fs::remove_dir_all(&bogdy_install);
        let _ = fs::remove_dir_all(&lc_install);
        let _ = fs::remove_dir_all(&game);
    }
}
