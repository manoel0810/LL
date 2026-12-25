use std::collections::BTreeMap;
use std::path::Path;

use anyhow::{Context, Result, ensure};
use serde::Serialize;

use crate::catalog::RuntimeManifestV2;
use crate::isolation::ProvisionedEnvironment;

use super::{LaunchPlan, resolve_inside, trim_path};

#[derive(Debug, Clone, Default, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ShaderProgress {
    pub active: bool,
    pub mode: String,
    pub play_when_done: bool,
    pub done: Option<u64>,
    pub total: Option<u64>,
    pub percent: Option<f64>,
    pub cached: Option<u64>,
    pub translated: Option<u64>,
    pub pipelines: Option<u64>,
    pub skipped: Option<u64>,
    pub error: Option<String>,
    pub message: String,
}

#[derive(Debug, Default)]
pub struct ShaderPrepTracker {
    pub progress: ShaderProgress,
    pub has_error: bool,
}

impl ShaderPrepTracker {
    pub fn new(mode: &str, play_when_done: bool) -> Self {
        Self {
            progress: ShaderProgress {
                active: true,
                mode: mode.to_owned(),
                play_when_done,
                message: "Scanning game shader archives...".to_owned(),
                ..Default::default()
            },
            has_error: false,
        }
    }

    pub fn observe(&mut self, stream: &str, line: &str) -> bool {
        let text = line.trim();
        let mut changed = false;

        if let Some(rest) = text.strip_prefix("PROGRESS ")
            && let Some((done_s, total_s)) = rest.split_whitespace().next().and_then(|p| p.split_once('/'))
            && let (Ok(done), Ok(total)) = (done_s.parse::<u64>(), total_s.parse::<u64>())
            && total > 0
        {
            let clamped = done.min(total);
            self.progress.done = Some(clamped);
            self.progress.total = Some(total);
            self.progress.percent = Some((clamped as f64 / total as f64) * 100.0);
            self.progress.message = format!("{clamped}/{total}");
            changed = true;
        } else if let Some(rest) = text.strip_prefix("programs ")
            && let Some((done_s, tail)) = rest.trim().split_once(" translated of ")
            && let (Ok(done), Some(Ok(total))) = (
                done_s.parse::<u64>(),
                tail.split_whitespace().next().map(|s| s.parse::<u64>()),
            )
            && total > 0
        {
            let clamped = done.min(total);
            self.progress.done = Some(clamped);
            self.progress.total = Some(total);
            self.progress.percent = Some((clamped as f64 / total as f64) * 100.0);
            self.progress.translated = Some(clamped);
            self.progress.message = format!("{clamped}/{total} translated");
            changed = true;
        } else if let Some((prepared, total, cached, translated, pipelines, skipped)) =
            parse_prepared_summary(text)
        {
            self.progress.done = Some(prepared);
            self.progress.total = Some(total);
            self.progress.cached = Some(cached);
            self.progress.translated = Some(translated);
            self.progress.pipelines = Some(pipelines);
            self.progress.skipped = Some(skipped);
            self.progress.percent = Some(if total == 0 { 100.0 } else { (prepared as f64 / total as f64) * 100.0 });
            self.progress.message = text.to_owned();
            changed = true;
        }

        if (stream == "stderr" || text.starts_with("Shader preparation: "))
            && let Some(rest) = text.strip_prefix("Shader preparation: ")
            && let Some((count_s, msg)) = rest.split_once(' ')
            && let Ok(n) = count_s.parse::<u64>()
            && n > 0
            && (msg.contains("error") || msg.contains("failed"))
        {
            self.has_error = true;
            self.progress.error = Some(text.to_owned());
            self.progress.message = text.to_owned();
            changed = true;
        }

        changed
    }
}

fn parse_prepared_summary(text: &str) -> Option<(u64, u64, u64, u64, u64, u64)> {
    let body = text.strip_prefix("prepared ")?.trim_start();
    if body == "0/0 shaders (no shader containers found)" {
        return Some((0, 0, 0, 0, 0, 0));
    }
    let (counts, rest) = body.split_once(" shaders (")?;
    let (prepared_s, total_s) = counts.split_once('/')?;
    let (cached_s, rest) = rest.split_once(" cached, ")?;
    let (translated_s, rest) = rest.split_once(" newly translated, ")?;
    let (pipelines_s, rest) = rest.split_once(" pipelines, ")?;
    let skipped_s = rest.strip_suffix(" skipped)")?;
    Some((
        prepared_s.parse().ok()?,
        total_s.parse().ok()?,
        cached_s.parse().ok()?,
        translated_s.parse().ok()?,
        pipelines_s.parse().ok()?,
        skipped_s.parse().ok()?,
    ))
}

pub fn plan_shader_prep(
    manifest: &RuntimeManifestV2,
    install_root: &Path,
    env_dirs: &ProvisionedEnvironment,
    game_dir: &Path,
    mode: &str,
) -> Result<LaunchPlan> {
    let spec = manifest
        .shader_prep
        .as_ref()
        .filter(|s| s.supported)
        .with_context(|| format!("runtime '{}' does not support shader preparation", manifest.id))?;
    let arg_templates = spec
        .args_by_mode
        .get(mode)
        .with_context(|| format!("unknown shader preparation mode '{mode}'"))?;
    let program = resolve_inside(install_root, &spec.executable)?;
    ensure!(program.is_file(), "shader prep executable not found");

    let expand = |raw: &str| -> String {
        raw.replace("{installDir}", &trim_path(install_root))
            .replace("{gameDir}", &trim_path(game_dir))
            .replace("{dataDir}", &trim_path(&env_dirs.data_dir))
            .replace("{cacheDir}", &trim_path(&env_dirs.cache_dir))
            .replace("{logsDir}", &trim_path(&env_dirs.logs_dir))
    };

    let mut env = BTreeMap::new();
    env.insert("LARP_DATA_DIR".to_owned(), trim_path(&env_dirs.data_dir));
    env.insert("LARP_CACHE_DIR".to_owned(), trim_path(&env_dirs.cache_dir));

    Ok(LaunchPlan {
        runtime_id: manifest.id.clone(),
        mode: format!("shaders-{mode}"),
        program,
        args: arg_templates.iter().map(|a| expand(a)).collect(),
        working_dir: install_root.to_path_buf(),
        clear_env_prefixes: vec!["LARP_".to_owned()],
        env,
        hidden_window: true,
        ignored_user_env_lines: Vec::new(),
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catalog::{default_catalog_dir, load_catalog_from_dir};
    use crate::isolation::provision_environment;
    use crate::workspace::{SaveMode, WorkspacePaths};
    use std::fs;
    use std::time::{SystemTime, UNIX_EPOCH};

    #[test]
    fn plans_vodka_shader_prep_for_all_three_modes() {
        let catalog = load_catalog_from_dir(&default_catalog_dir()).expect("catalog");
        let vodka = &catalog.iter().find(|r| r.manifest.id == "vodka").expect("vodka").manifest;
        let nanos = SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_nanos();
        let ws = std::env::temp_dir().join(format!("bl-sh-ws-{nanos}"));
        let install = std::env::temp_dir().join(format!("bl-sh-in-{nanos}"));
        let game = std::env::temp_dir().join(format!("bl-sh-gm-{nanos}"));
        fs::create_dir_all(&install).unwrap();
        fs::create_dir_all(&game).unwrap();
        fs::write(install.join("vodka.exe"), b"").unwrap();

        let env = provision_environment(&WorkspacePaths::from_root(ws.clone()), vodka, SaveMode::Isolated).unwrap();
        let fast = plan_shader_prep(vodka, &install, &env, &game, "fast").unwrap();
        let bal = plan_shader_prep(vodka, &install, &env, &game, "balanced").unwrap();
        let full = plan_shader_prep(vodka, &install, &env, &game, "full").unwrap();

        assert_eq!(fast.args[0], "prepare-shaders");
        assert!(bal.args.contains(&"balanced".to_owned()));
        assert!(full.args.contains(&"--pipelines".to_owned()));

        let _ = fs::remove_dir_all(&ws);
        let _ = fs::remove_dir_all(&install);
        let _ = fs::remove_dir_all(&game);
    }

    #[test]
    fn tracker_parses_progress_summary_and_errors() {
        let mut tracker = ShaderPrepTracker::new("full", true);
        assert!(tracker.observe("stdout", "PROGRESS 25/100"));
        assert_eq!(tracker.progress.percent, Some(25.0));

        assert!(tracker.observe("stdout", "programs 40 translated of 80"));
        assert_eq!(tracker.progress.translated, Some(40));
        assert_eq!(tracker.progress.percent, Some(50.0));

        assert!(tracker.observe(
            "stdout",
            "prepared 100/100 shaders (60 cached, 40 newly translated, 250 pipelines, 0 skipped)"
        ));
        assert_eq!(tracker.progress.cached, Some(60));
        assert_eq!(tracker.progress.pipelines, Some(250));

        assert!(tracker.observe("stderr", "Shader preparation: 3 shader cache errors."));
        assert!(tracker.has_error);
    }
}
