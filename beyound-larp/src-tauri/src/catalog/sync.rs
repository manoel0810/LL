use std::collections::HashSet;
use std::fs;
use std::path::Path;

use anyhow::{Context, Result, ensure};
use serde::Serialize;

use super::{CatalogIndexV2, RuntimeManifestV2, sha256_hex};

pub const DEFAULT_REMOTE_CATALOG_BASE_URL: &str =
    "https://raw.githubusercontent.com/manoel0810/LL/feat/beyound-larp/catalog/v2";

const ETAG_FILE: &str = ".etag";

#[derive(Debug, Clone)]
pub enum FetchOutcome {
    NotModified,
    Ok {
        bytes: Vec<u8>,
        etag: Option<String>,
    },
}

pub trait CatalogHttpClient {
    fn get_bytes(&self, url: &str, if_none_match: Option<&str>) -> Result<FetchOutcome>;
}

pub struct ReqwestCatalogClient {
    client: reqwest::blocking::Client,
}

impl ReqwestCatalogClient {
    pub fn new() -> Result<Self> {
        let client = reqwest::blocking::Client::builder()
            .user_agent("BeyoundLarp/0.1")
            .timeout(std::time::Duration::from_secs(20))
            .build()
            .context("building HTTP client for catalog sync")?;
        Ok(Self { client })
    }
}

impl CatalogHttpClient for ReqwestCatalogClient {
    fn get_bytes(&self, url: &str, if_none_match: Option<&str>) -> Result<FetchOutcome> {
        let mut req = self.client.get(url);
        if let Some(etag) = if_none_match {
            req = req.header(reqwest::header::IF_NONE_MATCH, etag);
        }
        let resp = req.send().with_context(|| format!("GET {url}"))?;
        if resp.status() == reqwest::StatusCode::NOT_MODIFIED {
            return Ok(FetchOutcome::NotModified);
        }
        ensure!(
            resp.status().is_success(),
            "HTTP {} while fetching {url}",
            resp.status().as_u16()
        );
        let etag = resp
            .headers()
            .get(reqwest::header::ETAG)
            .and_then(|v| v.to_str().ok())
            .map(str::to_owned);
        let bytes = resp
            .bytes()
            .with_context(|| format!("reading response body for {url}"))?
            .to_vec();
        Ok(FetchOutcome::Ok { bytes, etag })
    }
}

#[derive(Debug, Clone, Serialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CatalogSyncReport {
    pub not_modified: bool,
    pub updated: usize,
    pub unchanged: usize,
    pub removed: usize,
}

pub fn sync_remote_catalog(
    remote_dir: &Path,
    base_url: &str,
    client: &dyn CatalogHttpClient,
) -> Result<CatalogSyncReport> {
    fs::create_dir_all(remote_dir)
        .with_context(|| format!("creating remote catalog dir {}", remote_dir.display()))?;

    let trimmed_base = base_url.trim_end_matches('/');
    let etag_path = remote_dir.join(ETAG_FILE);
    let stored_etag = fs::read_to_string(&etag_path)
        .ok()
        .map(|s| s.trim().to_owned())
        .filter(|s| !s.is_empty());

    let index_url = format!("{trimmed_base}/index.json");
    let (index_bytes, new_etag) = match client.get_bytes(&index_url, stored_etag.as_deref())? {
        FetchOutcome::NotModified => {
            return Ok(CatalogSyncReport {
                not_modified: true,
                updated: 0,
                unchanged: 0,
                removed: 0,
            });
        }
        FetchOutcome::Ok { bytes, etag } => (bytes, etag),
    };

    let index: CatalogIndexV2 =
        serde_json::from_slice(&index_bytes).context("parsing remote catalog index.json")?;
    ensure!(
        index.schema_version == 2,
        "unsupported remote catalog schemaVersion {} (expected 2)",
        index.schema_version
    );

    let mut expected_files = HashSet::new();
    expected_files.insert("index.json".to_owned());

    let mut updated = 0usize;
    let mut unchanged = 0usize;

    for entry in &index.runtimes {
        ensure!(
            Path::new(&entry.file).components().count() == 1 && entry.file.ends_with(".json"),
            "invalid remote manifest filename '{}'",
            entry.file
        );
        expected_files.insert(entry.file.clone());

        let dest = remote_dir.join(&entry.file);
        if let Ok(existing) = fs::read(&dest)
            && sha256_hex(&existing).eq_ignore_ascii_case(&entry.sha256)
        {
            unchanged += 1;
            continue;
        }

        let manifest_url = format!("{trimmed_base}/{}", entry.file);
        let FetchOutcome::Ok { bytes, .. } = client.get_bytes(&manifest_url, None)? else {
            anyhow::bail!("unexpected 304 for manifest {}", entry.file);
        };

        let actual_sha = sha256_hex(&bytes);
        ensure!(
            actual_sha.eq_ignore_ascii_case(&entry.sha256),
            "SHA-256 mismatch for remote manifest {}: expected {}, got {}",
            entry.file,
            entry.sha256,
            actual_sha
        );

        let parsed: RuntimeManifestV2 = serde_json::from_slice(&bytes)
            .with_context(|| format!("parsing remote manifest {}", entry.file))?;
        ensure!(
            parsed.schema_version == 2 && parsed.id == entry.id,
            "remote manifest {} does not match index entry '{}'",
            entry.file,
            entry.id
        );

        write_atomic(&dest, &bytes)?;
        updated += 1;
    }

    write_atomic(&remote_dir.join("index.json"), &index_bytes)?;

    let mut removed = 0usize;
    for item in fs::read_dir(remote_dir)? {
        let item = item?;
        let name = item.file_name().to_string_lossy().to_string();
        if name.ends_with(".json") && !expected_files.contains(&name) && item.path().is_file() {
            fs::remove_file(item.path())?;
            removed += 1;
        }
    }

    if let Some(etag) = new_etag {
        write_atomic(&etag_path, etag.as_bytes())?;
    }

    Ok(CatalogSyncReport {
        not_modified: false,
        updated,
        unchanged,
        removed,
    })
}

fn write_atomic(target: &Path, bytes: &[u8]) -> Result<()> {
    let tmp = target.with_extension("json.tmp");
    fs::write(&tmp, bytes).with_context(|| format!("writing temp file {}", tmp.display()))?;
    fs::rename(&tmp, target)
        .with_context(|| format!("renaming {} -> {}", tmp.display(), target.display()))?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use std::cell::RefCell;
    use std::collections::HashMap;
    use std::rc::Rc;

    use super::*;
    use crate::catalog::{default_catalog_dir, load_merged_catalog};

    type EtagLog = Rc<RefCell<Vec<(String, Option<String>)>>>;

    #[derive(Clone, Default)]
    struct StubClient {
        responses: Rc<RefCell<HashMap<String, FetchOutcome>>>,
        last_etags: EtagLog,
    }

    impl CatalogHttpClient for StubClient {
        fn get_bytes(&self, url: &str, if_none_match: Option<&str>) -> Result<FetchOutcome> {
            self.last_etags
                .borrow_mut()
                .push((url.to_owned(), if_none_match.map(str::to_owned)));
            self.responses
                .borrow()
                .get(url)
                .cloned()
                .ok_or_else(|| anyhow::anyhow!("unexpected URL {url}"))
        }
    }

    fn temp_dir(label: &str) -> std::path::PathBuf {
        let nanos = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .expect("clock")
            .as_nanos();
        let path = std::env::temp_dir().join(format!("beyound-larp-{label}-{nanos}"));
        fs::create_dir_all(&path).expect("mkdir");
        path
    }

    #[test]
    fn syncs_manifest_respects_304_prunes_stale_and_user_wins() {
        let base_url = "https://example.invalid/catalog/v2";
        let bundled = default_catalog_dir();
        let remote = temp_dir("remote");
        let user = temp_dir("user");

        fs::write(remote.join("stale.json"), b"{}").expect("seed stale");

        let vodka_bytes = fs::read(bundled.join("vodka.json")).expect("read vodka");
        let vodka_sha = sha256_hex(&vodka_bytes);
        let index_json = serde_json::json!({
            "schemaVersion": 2,
            "generatedAt": "2026-12-24T22:00:00Z",
            "runtimes": [
                { "id": "vodka", "file": "vodka.json", "status": "active", "sha256": vodka_sha }
            ]
        });
        let index_bytes = serde_json::to_vec(&index_json).expect("serialize index");

        let client = StubClient::default();
        client.responses.borrow_mut().insert(
            format!("{base_url}/index.json"),
            FetchOutcome::Ok {
                bytes: index_bytes,
                etag: Some("\"etag-1\"".to_owned()),
            },
        );
        client.responses.borrow_mut().insert(
            format!("{base_url}/vodka.json"),
            FetchOutcome::Ok {
                bytes: vodka_bytes.clone(),
                etag: None,
            },
        );

        let report1 = sync_remote_catalog(&remote, base_url, &client).expect("first sync");
        assert!(!report1.not_modified);
        assert_eq!(report1.updated, 1);
        assert_eq!(report1.removed, 1);
        assert!(!remote.join("stale.json").exists());
        assert!(remote.join("vodka.json").exists());

        // Second sync returns 304 Not Modified with stored ETag
        client.responses.borrow_mut().insert(
            format!("{base_url}/index.json"),
            FetchOutcome::NotModified,
        );
        let report2 = sync_remote_catalog(&remote, base_url, &client).expect("second sync");
        assert!(report2.not_modified);
        let last = client.last_etags.borrow().last().cloned().expect("etag call");
        assert_eq!(last.1.as_deref(), Some("\"etag-1\""));

        // User override beats remote and bundled
        let user_vodka = String::from_utf8(vodka_bytes)
            .expect("utf8")
            .replace("\"status\": \"active\"", "\"status\": \"down\"");
        fs::write(user.join("vodka.json"), user_vodka).expect("write user override");

        let merged = load_merged_catalog(&bundled, &remote, &user).expect("merged");
        let vodka = merged
            .runtimes
            .iter()
            .find(|r| r.manifest.id == "vodka")
            .expect("vodka present");
        assert_eq!(vodka.origin, crate::catalog::CatalogOrigin::User);
        assert_eq!(vodka.manifest.status, crate::catalog::RuntimeStatusV2::Down);

        let _ = fs::remove_dir_all(&remote);
        let _ = fs::remove_dir_all(&user);
    }

    #[test]
    fn sync_rejects_bad_sha256_without_writing_manifest() {
        let base_url = "https://example.invalid/catalog/v2";
        let remote = temp_dir("remote-badsha");
        let index_bytes = br#"{"schemaVersion":2,"generatedAt":"2026-12-24T22:00:00Z","runtimes":[{"id":"vodka","file":"vodka.json","status":"active","sha256":"deadbeef"}]}"#.to_vec();

        let client = StubClient::default();
        client.responses.borrow_mut().insert(
            format!("{base_url}/index.json"),
            FetchOutcome::Ok {
                bytes: index_bytes,
                etag: None,
            },
        );
        client.responses.borrow_mut().insert(
            format!("{base_url}/vodka.json"),
            FetchOutcome::Ok {
                bytes: b"{}".to_vec(),
                etag: None,
            },
        );

        let err = sync_remote_catalog(&remote, base_url, &client).expect_err("must fail sha256");
        assert!(err.to_string().contains("SHA-256 mismatch"), "{err}");
        assert!(!remote.join("vodka.json").exists());

        let _ = fs::remove_dir_all(&remote);
    }
}
