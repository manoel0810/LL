pub mod catalog;
pub mod deps;
pub mod isolation;
pub mod launcher;
pub mod platform;
pub mod preflight;
pub mod workspace;

use std::collections::BTreeMap;
use std::fs;
use std::path::Path;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::thread;

use catalog::sync::{
    CatalogSyncReport, DEFAULT_REMOTE_CATALOG_BASE_URL, ReqwestCatalogClient, sync_remote_catalog,
};
use catalog::{CatalogIssue, LoadedRuntimeV2, RuntimeSummaryV2, default_catalog_dir, load_merged_catalog};
use deps::{DependencyProgress, RuntimeDependenciesDto};
use launcher::shaders::{ShaderPrepTracker, plan_shader_prep};
use launcher::{LogEntry, SessionManager, SessionSnapshot};
use preflight::integrity::{
    IntegrityProgress, IntegrityStatusDto, load_last_report, load_manifest, manifest_info,
    resolve_manifest_path, save_report, verify_game_integrity,
};
use preflight::SystemHealthReport;
use serde::Serialize;
use tauri::{AppHandle, Emitter, Manager, State};
use workspace::{
    GameDirCheck, LauncherSettings, LocalInstallation, SaveMode, WorkspacePaths,
    detect_runtime_in_folder, make_installation_id, resolve_game_executable, validate_game_dir,
};

struct AppState {
    paths: WorkspacePaths,
    settings: Mutex<LauncherSettings>,
    catalog: Mutex<Vec<LoadedRuntimeV2>>,
    issues: Mutex<Vec<CatalogIssue>>,
    session: SessionManager,
    integrity_running: Arc<AtomicBool>,
    integrity_cancel: Arc<AtomicBool>,
}

impl AppState {
    fn new() -> Self {
        let paths = WorkspacePaths::from_root(WorkspacePaths::default_root());
        let settings = LauncherSettings::load(&paths).unwrap_or_default();
        let merged = load_merged_catalog(
            &default_catalog_dir(),
            &paths.remote_catalog_dir(),
            &paths.user_catalog_dir(),
        )
        .unwrap_or(catalog::MergedCatalog {
            runtimes: Vec::new(),
            issues: Vec::new(),
        });
        Self {
            paths,
            settings: Mutex::new(settings),
            catalog: Mutex::new(merged.runtimes),
            issues: Mutex::new(merged.issues),
            session: SessionManager::default(),
            integrity_running: Arc::new(AtomicBool::new(false)),
            integrity_cancel: Arc::new(AtomicBool::new(false)),
        }
    }

    fn reload_catalog_inner(&self) -> Result<(Vec<LoadedRuntimeV2>, Vec<CatalogIssue>), String> {
        let merged = load_merged_catalog(
            &default_catalog_dir(),
            &self.paths.remote_catalog_dir(),
            &self.paths.user_catalog_dir(),
        )
        .map_err(|e| format!("{e:#}"))?;
        *self.catalog.lock().expect("lock") = merged.runtimes.clone();
        *self.issues.lock().expect("lock") = merged.issues.clone();
        Ok((merged.runtimes, merged.issues))
    }

    fn start_game_session(&self, app: &AppHandle) -> Result<SessionSnapshot, String> {
        let settings = self.settings.lock().expect("lock").clone();
        let game_dir_str = settings
            .game_dir
            .clone()
            .ok_or_else(|| "Select a game folder before launching.".to_owned())?;
        let game_dir = Path::new(&game_dir_str);
        if !game_dir.is_dir() {
            return Err(format!("Game folder '{}' does not exist.", game_dir.display()));
        }

        let installation = settings
            .active_installation()
            .cloned()
            .ok_or_else(|| "Select or import a runtime installation first.".to_owned())?;

        let catalog = self.catalog.lock().expect("lock").clone();
        let manifest = catalog
            .iter()
            .find(|r| r.manifest.id == installation.runtime_id)
            .map(|r| &r.manifest)
            .ok_or_else(|| format!("Runtime '{}' is missing from catalog.", installation.runtime_id))?;

        let save_mode = settings.save_mode_for(&manifest.id);
        let use_fallback = settings.use_fallback_for(&manifest.id);
        let env_dirs = isolation::provision_environment(&self.paths, manifest, save_mode)
            .map_err(|e| format!("{e:#}"))?;

        let plan = launcher::plan_launch(
            manifest,
            Path::new(&installation.root_path),
            &env_dirs,
            game_dir,
            use_fallback,
            &BTreeMap::new(),
        )
        .map_err(|e| format!("{e:#}"))?;

        let app_for_log = app.clone();
        let emit_log: Arc<dyn Fn(LogEntry) + Send + Sync> = Arc::new(move |entry| {
            let _ = app_for_log.emit("session-log", entry);
        });
        let app_for_state = app.clone();
        let emit_state: Arc<dyn Fn(SessionSnapshot) + Send + Sync> = Arc::new(move |snap| {
            let _ = app_for_state.emit("session-state", snap);
        });

        self.session
            .start(&plan, &env_dirs.logs_dir, emit_log, emit_state)
            .map_err(|e| format!("{e:#}"))
    }
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AppInfo {
    pub name: String,
    pub version: String,
    pub platform: String,
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct WorkspaceStateDto {
    pub workspace_root: String,
    pub user_catalog_dir: String,
    pub environments_dir: String,
    pub vault_dir: String,
    pub game_dir: Option<String>,
    pub active_installation_id: Option<String>,
    pub installations: Vec<LocalInstallation>,
    pub save_mode_by_runtime: BTreeMap<String, SaveMode>,
    pub use_fallback_by_runtime: BTreeMap<String, bool>,
    pub catalog_issues: Vec<CatalogIssue>,
    pub session: SessionSnapshot,
}

impl WorkspaceStateDto {
    fn from_state(state: &AppState) -> Self {
        let s = state.settings.lock().expect("lock").clone();
        let issues = state.issues.lock().expect("lock").clone();
        Self {
            workspace_root: state.paths.root.to_string_lossy().to_string(),
            user_catalog_dir: state.paths.user_catalog_dir().to_string_lossy().to_string(),
            environments_dir: state.paths.environments_dir().to_string_lossy().to_string(),
            vault_dir: state.paths.vault_dir().to_string_lossy().to_string(),
            game_dir: s.game_dir,
            active_installation_id: s.active_installation_id,
            installations: s.installations,
            save_mode_by_runtime: s.save_mode_by_runtime,
            use_fallback_by_runtime: s.use_fallback_by_runtime,
            catalog_issues: issues,
            session: state.session.snapshot(),
        }
    }
}

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct CatalogSyncResponse {
    pub report: CatalogSyncReport,
    pub runtimes: Vec<RuntimeSummaryV2>,
    pub issues: Vec<CatalogIssue>,
}

#[tauri::command]
fn get_app_info() -> AppInfo {
    AppInfo {
        name: "Beyound Larp".to_owned(),
        version: env!("CARGO_PKG_VERSION").to_owned(),
        platform: std::env::consts::OS.to_owned(),
    }
}

#[tauri::command]
fn get_workspace_state(state: State<'_, AppState>) -> WorkspaceStateDto {
    WorkspaceStateDto::from_state(&state)
}

#[tauri::command]
fn set_game_dir(path: String, state: State<'_, AppState>) -> Result<GameDirCheck, String> {
    let check = validate_game_dir(&path).map_err(|e| format!("{e:#}"))?;
    let mut settings = state.settings.lock().expect("lock");
    settings.game_dir = Some(check.path.clone());
    settings.save(&state.paths).map_err(|e| format!("{e:#}"))?;
    Ok(check)
}

#[tauri::command]
fn list_catalog_v2(state: State<'_, AppState>) -> Vec<RuntimeSummaryV2> {
    state
        .catalog
        .lock()
        .expect("lock")
        .iter()
        .map(RuntimeSummaryV2::from)
        .collect()
}

#[tauri::command]
fn reload_catalog_v2(state: State<'_, AppState>) -> Result<CatalogSyncResponse, String> {
    let (runtimes, issues) = state.reload_catalog_inner()?;
    Ok(CatalogSyncResponse {
        report: CatalogSyncReport {
            not_modified: false,
            updated: 0,
            unchanged: runtimes.len(),
            removed: 0,
        },
        runtimes: runtimes.iter().map(RuntimeSummaryV2::from).collect(),
        issues,
    })
}

#[tauri::command]
fn sync_catalog_v2(state: State<'_, AppState>) -> Result<CatalogSyncResponse, String> {
    let client = ReqwestCatalogClient::new().map_err(|e| format!("{e:#}"))?;
    let report = sync_remote_catalog(
        &state.paths.remote_catalog_dir(),
        DEFAULT_REMOTE_CATALOG_BASE_URL,
        &client,
    )
    .map_err(|e| format!("{e:#}"))?;
    let (runtimes, issues) = state.reload_catalog_inner()?;
    Ok(CatalogSyncResponse {
        report,
        runtimes: runtimes.iter().map(RuntimeSummaryV2::from).collect(),
        issues,
    })
}

#[tauri::command]
fn import_local_installation(
    folder_path: String,
    runtime_id: Option<String>,
    state: State<'_, AppState>,
) -> Result<WorkspaceStateDto, String> {
    let root = Path::new(folder_path.trim());
    if !root.is_dir() {
        return Err(format!("Folder '{}' does not exist.", root.display()));
    }

    let catalog = state.catalog.lock().expect("lock").clone();
    let detected = detect_runtime_in_folder(root, &catalog);

    let chosen_runtime_id = runtime_id
        .filter(|s| !s.trim().is_empty())
        .or_else(|| detected.as_ref().map(|d| d.runtime_id.clone()))
        .ok_or_else(|| {
            "Could not detect a matching runtime in that folder. Pick one manually.".to_owned()
        })?;

    let manifest = catalog
        .iter()
        .find(|r| r.manifest.id == chosen_runtime_id)
        .map(|r| &r.manifest)
        .ok_or_else(|| format!("Unknown runtime '{chosen_runtime_id}'."))?;

    let detected_version = detected
        .filter(|d| d.runtime_id == chosen_runtime_id)
        .and_then(|d| d.detected_version);
    let display_name = match &detected_version {
        Some(ver) => format!("{} {ver}", manifest.short_name),
        None => root
            .file_name()
            .map(|n| format!("{} ({})", manifest.short_name, n.to_string_lossy()))
            .unwrap_or_else(|| manifest.name.clone()),
    };

    let id = make_installation_id(&chosen_runtime_id, root);
    let installation = LocalInstallation {
        id: id.clone(),
        display_name,
        root_path: root.to_string_lossy().to_string(),
        runtime_id: chosen_runtime_id,
        detected_version,
    };

    let mut settings = state.settings.lock().expect("lock");
    settings.installations.retain(|i| i.id != id);
    settings.installations.push(installation);
    settings.active_installation_id = Some(id);
    settings.save(&state.paths).map_err(|e| format!("{e:#}"))?;
    drop(settings);

    Ok(WorkspaceStateDto::from_state(&state))
}

#[tauri::command]
fn remove_installation(
    installation_id: String,
    state: State<'_, AppState>,
) -> Result<WorkspaceStateDto, String> {
    let mut settings = state.settings.lock().expect("lock");
    settings.installations.retain(|i| i.id != installation_id);
    if settings.active_installation_id.as_deref() == Some(installation_id.as_str()) {
        settings.active_installation_id = settings.installations.first().map(|i| i.id.clone());
    }
    settings.save(&state.paths).map_err(|e| format!("{e:#}"))?;
    drop(settings);
    Ok(WorkspaceStateDto::from_state(&state))
}

#[tauri::command]
fn set_active_installation(
    installation_id: String,
    state: State<'_, AppState>,
) -> Result<WorkspaceStateDto, String> {
    let mut settings = state.settings.lock().expect("lock");
    if !settings.installations.iter().any(|i| i.id == installation_id) {
        return Err(format!("Installation '{installation_id}' not found."));
    }
    settings.active_installation_id = Some(installation_id);
    settings.save(&state.paths).map_err(|e| format!("{e:#}"))?;
    drop(settings);
    Ok(WorkspaceStateDto::from_state(&state))
}

#[tauri::command]
fn set_runtime_save_mode(
    runtime_id: String,
    mode: SaveMode,
    state: State<'_, AppState>,
) -> Result<WorkspaceStateDto, String> {
    let catalog = state.catalog.lock().expect("lock").clone();
    let manifest = catalog
        .iter()
        .find(|r| r.manifest.id == runtime_id)
        .map(|r| &r.manifest)
        .ok_or_else(|| format!("Unknown runtime '{runtime_id}'."))?;

    isolation::provision_environment(&state.paths, manifest, mode)
        .map_err(|e| format!("{e:#}"))?;

    let mut settings = state.settings.lock().expect("lock");
    settings.save_mode_by_runtime.insert(runtime_id, mode);
    settings.save(&state.paths).map_err(|e| format!("{e:#}"))?;
    drop(settings);
    Ok(WorkspaceStateDto::from_state(&state))
}

#[tauri::command]
fn set_runtime_use_fallback(
    runtime_id: String,
    use_fallback: bool,
    state: State<'_, AppState>,
) -> Result<WorkspaceStateDto, String> {
    let mut settings = state.settings.lock().expect("lock");
    settings
        .use_fallback_by_runtime
        .insert(runtime_id, use_fallback);
    settings.save(&state.paths).map_err(|e| format!("{e:#}"))?;
    drop(settings);
    Ok(WorkspaceStateDto::from_state(&state))
}

#[tauri::command]
fn start_session(app: AppHandle, state: State<'_, AppState>) -> Result<SessionSnapshot, String> {
    state.start_game_session(&app)
}

#[tauri::command]
fn stop_session(state: State<'_, AppState>) -> Result<(), String> {
    state.session.stop().map_err(|e| format!("{e:#}"))
}

#[tauri::command]
fn get_session_state(state: State<'_, AppState>) -> SessionSnapshot {
    state.session.snapshot()
}

#[tauri::command]
fn reveal_path(path: String) -> Result<(), String> {
    let target = Path::new(path.trim());
    if !target.exists() {
        fs::create_dir_all(target).map_err(|e| format!("{e:#}"))?;
    }
    platform::reveal_path(target).map_err(|e| format!("{e:#}"))
}

// --- Phase 2: System Health, CYBERLEEK Integrity, Dependencies & Shader Prep ---

#[tauri::command]
fn get_system_health(state: State<'_, AppState>) -> SystemHealthReport {
    let settings = state.settings.lock().expect("lock").clone();
    let target_exe = settings
        .game_dir
        .as_deref()
        .map(|d| resolve_game_executable(Path::new(d)).to_string_lossy().to_string());
    preflight::run_system_health(&state.paths, target_exe.as_deref())
}

#[tauri::command]
fn apply_remediation(id: String, state: State<'_, AppState>) -> Result<String, String> {
    let settings = state.settings.lock().expect("lock").clone();
    let target_exe = settings
        .game_dir
        .as_deref()
        .map(|d| resolve_game_executable(Path::new(d)).to_string_lossy().to_string());
    preflight::apply_remediation(&id, target_exe.as_deref()).map_err(|e| format!("{e:#}"))
}

#[tauri::command]
fn get_integrity_status(state: State<'_, AppState>) -> IntegrityStatusDto {
    let manifest = resolve_manifest_path(&state.paths).and_then(|p| {
        load_manifest(&p).ok().map(|m| manifest_info(&p, &m))
    });
    IntegrityStatusDto {
        manifest,
        last_report: load_last_report(&state.paths),
        running: state.integrity_running.load(Ordering::Relaxed),
    }
}

#[tauri::command]
fn start_integrity_check(app: AppHandle, state: State<'_, AppState>) -> Result<(), String> {
    if state.integrity_running.swap(true, Ordering::SeqCst) {
        return Err("An integrity check is already running.".to_owned());
    }
    state.integrity_cancel.store(false, Ordering::SeqCst);

    let settings = state.settings.lock().expect("lock").clone();
    let Some(game_dir_str) = settings.game_dir else {
        state.integrity_running.store(false, Ordering::SeqCst);
        return Err("Select a game folder first.".to_owned());
    };
    let Some(manifest_path) = resolve_manifest_path(&state.paths) else {
        state.integrity_running.store(false, Ordering::SeqCst);
        return Err("game-integrity-manifest.json not found.".to_owned());
    };
    let manifest = match load_manifest(&manifest_path) {
        Ok(m) => m,
        Err(e) => {
            state.integrity_running.store(false, Ordering::SeqCst);
            return Err(format!("{e:#}"));
        }
    };

    let paths = state.paths.clone();
    let running = Arc::clone(&state.integrity_running);
    let cancel = Arc::clone(&state.integrity_cancel);
    thread::spawn(move || {
        let app_prog = app.clone();
        let emit_progress = move |p: IntegrityProgress| {
            let _ = app_prog.emit("integrity-progress", p);
        };
        let result = verify_game_integrity(Path::new(&game_dir_str), &manifest, &cancel, &emit_progress);
        running.store(false, Ordering::SeqCst);
        match result {
            Ok(report) => {
                if !report.cancelled {
                    let _ = save_report(&paths, &report);
                }
                let _ = app.emit("integrity-complete", report);
            }
            Err(err) => {
                let _ = app.emit("integrity-error", format!("{err:#}"));
            }
        }
    });

    Ok(())
}

#[tauri::command]
fn cancel_integrity_check(state: State<'_, AppState>) {
    state.integrity_cancel.store(true, Ordering::SeqCst);
}

#[tauri::command]
fn list_runtime_dependencies(
    gpu_vendor: Option<String>,
    state: State<'_, AppState>,
) -> Result<RuntimeDependenciesDto, String> {
    let settings = state.settings.lock().expect("lock").clone();
    let Some(install) = settings.active_installation() else {
        return Ok(RuntimeDependenciesDto {
            dependencies: Vec::new(),
            post_install: None,
        });
    };
    let catalog = state.catalog.lock().expect("lock").clone();
    let Some(entry) = catalog.iter().find(|r| r.manifest.id == install.runtime_id) else {
        return Ok(RuntimeDependenciesDto {
            dependencies: Vec::new(),
            post_install: None,
        });
    };
    let vendor = gpu_vendor.unwrap_or_else(|| "nvidia".to_owned());
    Ok(deps::inspect_dependencies(Path::new(&install.root_path), &entry.manifest, &vendor))
}

#[tauri::command]
fn install_dependency(
    package_id: String,
    app: AppHandle,
    state: State<'_, AppState>,
) -> Result<(), String> {
    let settings = state.settings.lock().expect("lock").clone();
    let install = settings
        .active_installation()
        .cloned()
        .ok_or_else(|| "No active runtime installation.".to_owned())?;
    let emit_progress = move |p: DependencyProgress| {
        let _ = app.emit("dependency-progress", p);
    };
    deps::install_dependency(Path::new(&install.root_path), &package_id, &emit_progress)
        .map_err(|e| format!("{e:#}"))
}

#[tauri::command]
fn import_dependency_file(
    package_id: String,
    source_path: String,
    state: State<'_, AppState>,
) -> Result<String, String> {
    let settings = state.settings.lock().expect("lock").clone();
    let install = settings
        .active_installation()
        .cloned()
        .ok_or_else(|| "No active runtime installation.".to_owned())?;
    deps::import_dependency_file(
        Path::new(&install.root_path),
        &package_id,
        Path::new(source_path.trim()),
    )
    .map_err(|e| format!("{e:#}"))
}

#[tauri::command]
fn run_post_install_hook(state: State<'_, AppState>) -> Result<(), String> {
    let settings = state.settings.lock().expect("lock").clone();
    let install = settings
        .active_installation()
        .cloned()
        .ok_or_else(|| "No active runtime installation.".to_owned())?;
    let catalog = state.catalog.lock().expect("lock").clone();
    let manifest = catalog
        .iter()
        .find(|r| r.manifest.id == install.runtime_id)
        .map(|r| &r.manifest)
        .ok_or_else(|| "Runtime not found in catalog.".to_owned())?;
    deps::run_post_install_hook(Path::new(&install.root_path), manifest)
        .map_err(|e| format!("{e:#}"))
}

#[tauri::command]
fn start_shader_prep(
    mode: String,
    play_when_done: bool,
    app: AppHandle,
    state: State<'_, AppState>,
) -> Result<SessionSnapshot, String> {
    let settings = state.settings.lock().expect("lock").clone();
    let game_dir_str = settings
        .game_dir
        .clone()
        .ok_or_else(|| "Select a game folder first.".to_owned())?;
    let install = settings
        .active_installation()
        .cloned()
        .ok_or_else(|| "Select or import a runtime installation first.".to_owned())?;
    let catalog = state.catalog.lock().expect("lock").clone();
    let manifest = catalog
        .iter()
        .find(|r| r.manifest.id == install.runtime_id)
        .map(|r| &r.manifest)
        .ok_or_else(|| "Runtime not found in catalog.".to_owned())?;

    let save_mode = settings.save_mode_for(&manifest.id);
    let env_dirs = isolation::provision_environment(&state.paths, manifest, save_mode)
        .map_err(|e| format!("{e:#}"))?;
    let plan = plan_shader_prep(manifest, Path::new(&install.root_path), &env_dirs, Path::new(&game_dir_str), &mode)
        .map_err(|e| format!("{e:#}"))?;

    let tracker = Arc::new(Mutex::new(ShaderPrepTracker::new(&mode, play_when_done)));
    let _ = app.emit("shader-progress", tracker.lock().expect("lock").progress.clone());

    let app_log = app.clone();
    let tracker_log = Arc::clone(&tracker);
    let emit_log: Arc<dyn Fn(LogEntry) + Send + Sync> = Arc::new(move |entry| {
        if let Ok(mut tr) = tracker_log.lock()
            && tr.observe(&entry.stream, &entry.line)
        {
            let _ = app_log.emit("shader-progress", tr.progress.clone());
        }
        let _ = app_log.emit("session-log", entry);
    });

    let app_state = app.clone();
    let emit_state: Arc<dyn Fn(SessionSnapshot) + Send + Sync> = Arc::new(move |snap| {
        let _ = app_state.emit("session-state", snap);
    });

    let app_exit = app.clone();
    let tracker_exit = Arc::clone(&tracker);
    let on_exit: Arc<dyn Fn(Option<i32>) + Send + Sync> = Arc::new(move |code| {
        let (final_progress, should_play) = {
            let mut tr = tracker_exit.lock().expect("lock");
            tr.progress.active = false;
            let ok = code == Some(0) && !tr.has_error;
            if !ok && tr.progress.error.is_none() {
                tr.progress.error = Some(format!("Shader preparation exited with code {code:?}."));
            }
            let play = ok && tr.progress.play_when_done;
            (tr.progress.clone(), play)
        };
        let _ = app_exit.emit("shader-progress", final_progress);
        if should_play {
            let app_play = app_exit.clone();
            let _ = app_exit.run_on_main_thread(move || {
                let st = app_play.state::<AppState>();
                let _ = st.start_game_session(&app_play);
            });
        }
    });

    state
        .session
        .start_with_exit(&plan, &env_dirs.logs_dir, emit_log, emit_state, Some(on_exit))
        .map_err(|e| format!("{e:#}"))
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .manage(AppState::new())
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_single_instance::init(|_app, _args, _cwd| {}))
        .invoke_handler(tauri::generate_handler![
            get_app_info,
            get_workspace_state,
            set_game_dir,
            list_catalog_v2,
            reload_catalog_v2,
            sync_catalog_v2,
            import_local_installation,
            remove_installation,
            set_active_installation,
            set_runtime_save_mode,
            set_runtime_use_fallback,
            start_session,
            stop_session,
            get_session_state,
            reveal_path,
            get_system_health,
            apply_remediation,
            get_integrity_status,
            start_integrity_check,
            cancel_integrity_check,
            list_runtime_dependencies,
            install_dependency,
            import_dependency_file,
            run_post_install_hook,
            start_shader_prep,
        ])
        .run(tauri::generate_context!())
        .expect("error while running Beyound Larp");
}
