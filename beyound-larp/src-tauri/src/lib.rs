pub mod catalog;

use catalog::{RuntimeSummaryV2, default_catalog_dir, load_catalog_from_dir};
use serde::Serialize;

#[derive(Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct AppInfo {
    pub name: String,
    pub version: String,
    pub platform: String,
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
fn list_catalog_v2() -> Result<Vec<RuntimeSummaryV2>, String> {
    let dir = default_catalog_dir();
    let loaded = load_catalog_from_dir(&dir).map_err(|e| format!("{e:#}"))?;
    Ok(loaded.iter().map(RuntimeSummaryV2::from).collect())
}

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    tauri::Builder::default()
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_single_instance::init(|_app, _args, _cwd| {}))
        .invoke_handler(tauri::generate_handler![get_app_info, list_catalog_v2])
        .run(tauri::generate_context!())
        .expect("error while running Beyound Larp");
}
