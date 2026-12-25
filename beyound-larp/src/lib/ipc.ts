import { invoke, isTauri } from '@tauri-apps/api/core'
import { listen, type UnlistenFn } from '@tauri-apps/api/event'

export type RuntimeStatusV2 = 'active' | 'down' | 'deprecated' | 'experimental'
export type LaunchModeV2 = 'delegate-launcher' | 'direct-cli' | 'script'
export type CatalogOrigin = 'bundled' | 'remote' | 'user' | 'user-legacy-v1'
export type SaveMode = 'vault' | 'isolated'
export type CheckStatus = 'ok' | 'warn' | 'bad' | 'info'
export type DependencyStatus = 'verified' | 'needs-repair' | 'missing'

export interface RuntimeSummaryV2 {
  id: string
  name: string
  shortName: string
  status: RuntimeStatusV2
  provider: string
  homepage: string | null
  channelCount: number
  optionCount: number
  isolationMode: string
  saveVaultMode: string
  launchMode: LaunchModeV2
  hasFallbackLaunch: boolean
  managedByNativeLauncher: boolean
  sha256: string
  origin: CatalogOrigin
  legacyV1: boolean
}

export interface CatalogIssue {
  file: string
  message: string
}

export interface CatalogSyncReport {
  notModified: boolean
  updated: number
  unchanged: number
  removed: number
}

export interface CatalogSyncResponse {
  report: CatalogSyncReport
  runtimes: RuntimeSummaryV2[]
  issues: CatalogIssue[]
}

export interface LocalInstallation {
  id: string
  displayName: string
  rootPath: string
  runtimeId: string
  detectedVersion: string | null
}

export interface GameDirCheck {
  path: string
  valid: boolean
  detectedExecutable: string | null
  warning: string | null
}

export interface LogEntry {
  timestampMs: number
  stream: string
  line: string
}

export interface SessionSnapshot {
  active: boolean
  runtimeId: string | null
  mode: string | null
  pid: number | null
  logPath: string | null
  lastExitCode: number | null
}

export interface WorkspaceState {
  workspaceRoot: string
  userCatalogDir: string
  environmentsDir: string
  vaultDir: string
  gameDir: string | null
  activeInstallationId: string | null
  installations: LocalInstallation[]
  saveModeByRuntime: Record<string, SaveMode>
  useFallbackByRuntime: Record<string, boolean>
  catalogIssues: CatalogIssue[]
  session: SessionSnapshot
}

export interface AppInfo {
  name: string
  version: string
  platform: string
  nativeBackend: boolean
}

export interface RemediationPlan {
  id: string
  title: string
  explanation: string
  commandPreview: string
  requiresElevation: boolean
}

export interface HealthCheck {
  id: string
  titleKey: string
  status: CheckStatus
  summary: string
  detail: string
  remediation: RemediationPlan | null
}

export interface HardwareFacts {
  os: string
  gpuName: string
  gpuVendor: string
  vramGb: number
  nvidiaDriver: string | null
  ramGb: number
  freeDiskGb: number
  hagsEnabled: boolean | null
}

export interface SystemHealthReport {
  facts: HardwareFacts
  checks: HealthCheck[]
  issueCount: number
}

export interface IntegrityManifestInfo {
  sourceTag: string
  sourceFolderName: string
  totalFiles: number
  totalSizeBytes: number
  manifestPath: string
}

export interface IntegrityMismatch {
  relativePath: string
  kind: 'missing' | 'size-mismatch' | 'hash-mismatch'
  expectedSize: number
  actualSize: number | null
  expectedSha256: string
  actualSha256: string | null
}

export interface IntegrityReport {
  referenceSource: string
  gameDir: string
  checkedAtUnix: number
  totalFiles: number
  okFiles: number
  mismatches: IntegrityMismatch[]
  passed: boolean
  cancelled: boolean
}

export interface IntegrityProgress {
  active: boolean
  percent: number
  checkedFiles: number
  totalFiles: number
  currentFile: string
  bytesChecked: number
  totalBytes: number
}

export interface IntegrityStatusDto {
  manifest: IntegrityManifestInfo | null
  lastReport: IntegrityReport | null
  running: boolean
}

export interface DependencyInfo {
  id: string
  title: string
  detail: string
  status: DependencyStatus
  recommended: boolean
  downloadable: boolean
  missingFiles: string[]
  mismatchedFiles: string[]
}

export interface PostInstallStatus {
  executable: string
  args: string[]
  completed: boolean
  missingFiles: string[]
}

export interface RuntimeDependenciesDto {
  dependencies: DependencyInfo[]
  postInstall: PostInstallStatus | null
}

export interface DependencyProgress {
  id: string
  bytes: number
  total: number | null
  message: string
}

export interface ShaderProgress {
  active: boolean
  mode: string
  playWhenDone: boolean
  done: number | null
  total: number | null
  percent: number | null
  cached: number | null
  translated: number | null
  pipelines: number | null
  skipped: number | null
  error: string | null
  message: string
}

const PREVIEW_RUNTIMES: RuntimeSummaryV2[] = [
  {
    id: 'larpcity',
    name: 'LarpCity',
    shortName: 'LarpCity',
    status: 'active',
    provider: 'forgejo',
    homepage: 'https://git.larpcity.xyz/larpcity/larp',
    channelCount: 4,
    optionCount: 6,
    isolationMode: 'dedicated-env',
    saveVaultMode: 'junction-default',
    launchMode: 'direct-cli',
    hasFallbackLaunch: false,
    managedByNativeLauncher: false,
    sha256: 'preview',
    origin: 'bundled',
    legacyV1: false,
  },
  {
    id: 'vodka',
    name: 'VODKA',
    shortName: 'VODKA',
    status: 'active',
    provider: 'forgejo',
    homepage: 'https://git.vodka.build/skuza/vodka',
    channelCount: 1,
    optionCount: 0,
    isolationMode: 'dedicated-env',
    saveVaultMode: 'junction-default',
    launchMode: 'delegate-launcher',
    hasFallbackLaunch: true,
    managedByNativeLauncher: true,
    sha256: 'preview',
    origin: 'bundled',
    legacyV1: false,
  },
]

const EMPTY_SESSION: SessionSnapshot = {
  active: false,
  runtimeId: null,
  mode: null,
  pid: null,
  logPath: null,
  lastExitCode: null,
}

export function isRunningInTauri(): boolean {
  return isTauri()
}

export async function getAppInfo(): Promise<AppInfo> {
  if (!isTauri()) {
    return { name: 'Beyound Larp', version: '0.1.0', platform: 'web', nativeBackend: false }
  }
  const info = await invoke<{ name: string; version: string; platform: string }>('get_app_info')
  return { ...info, nativeBackend: true }
}

export async function getWorkspaceState(): Promise<WorkspaceState> {
  if (!isTauri()) {
    return {
      workspaceRoot: '(preview)',
      userCatalogDir: '(preview)/catalog-user',
      environmentsDir: '(preview)/environments',
      vaultDir: '(preview)/vault',
      gameDir: null,
      activeInstallationId: null,
      installations: [],
      saveModeByRuntime: {},
      useFallbackByRuntime: {},
      catalogIssues: [],
      session: EMPTY_SESSION,
    }
  }
  return invoke<WorkspaceState>('get_workspace_state')
}

export async function setGameDir(path: string): Promise<GameDirCheck> {
  return invoke<GameDirCheck>('set_game_dir', { path })
}

export async function listCatalogV2(): Promise<RuntimeSummaryV2[]> {
  if (!isTauri()) return PREVIEW_RUNTIMES
  return invoke<RuntimeSummaryV2[]>('list_catalog_v2')
}

export async function reloadCatalogV2(): Promise<CatalogSyncResponse> {
  return invoke<CatalogSyncResponse>('reload_catalog_v2')
}

export async function syncCatalogV2(): Promise<CatalogSyncResponse> {
  return invoke<CatalogSyncResponse>('sync_catalog_v2')
}

export async function importLocalInstallation(
  folderPath: string,
  runtimeId?: string | null,
): Promise<WorkspaceState> {
  return invoke<WorkspaceState>('import_local_installation', {
    folderPath,
    runtimeId: runtimeId ?? null,
  })
}

export async function removeInstallation(installationId: string): Promise<WorkspaceState> {
  return invoke<WorkspaceState>('remove_installation', { installationId })
}

export async function setActiveInstallation(installationId: string): Promise<WorkspaceState> {
  return invoke<WorkspaceState>('set_active_installation', { installationId })
}

export async function setRuntimeSaveMode(
  runtimeId: string,
  mode: SaveMode,
): Promise<WorkspaceState> {
  return invoke<WorkspaceState>('set_runtime_save_mode', { runtimeId, mode })
}

export async function setRuntimeUseFallback(
  runtimeId: string,
  useFallback: boolean,
): Promise<WorkspaceState> {
  return invoke<WorkspaceState>('set_runtime_use_fallback', { runtimeId, useFallback })
}

export async function startSession(): Promise<SessionSnapshot> {
  return invoke<SessionSnapshot>('start_session')
}

export async function stopSession(): Promise<void> {
  return invoke<void>('stop_session')
}

export async function revealPath(path: string): Promise<void> {
  if (!isTauri()) return
  return invoke<void>('reveal_path', { path })
}

// --- Phase 2 ---

export async function getSystemHealth(): Promise<SystemHealthReport> {
  if (!isTauri()) {
    return {
      facts: {
        os: 'web',
        gpuName: 'Preview GPU',
        gpuVendor: 'nvidia',
        vramGb: 12,
        nvidiaDriver: '572.16',
        ramGb: 32,
        freeDiskGb: 120,
        hagsEnabled: true,
      },
      checks: [],
      issueCount: 0,
    }
  }
  return invoke<SystemHealthReport>('get_system_health')
}

export async function applyRemediation(id: string): Promise<string> {
  return invoke<string>('apply_remediation', { id })
}

export async function getIntegrityStatus(): Promise<IntegrityStatusDto> {
  if (!isTauri()) {
    return { manifest: null, lastReport: null, running: false }
  }
  return invoke<IntegrityStatusDto>('get_integrity_status')
}

export async function startIntegrityCheck(): Promise<void> {
  return invoke<void>('start_integrity_check')
}

export async function cancelIntegrityCheck(): Promise<void> {
  return invoke<void>('cancel_integrity_check')
}

export async function listRuntimeDependencies(
  gpuVendor?: string,
): Promise<RuntimeDependenciesDto> {
  if (!isTauri()) {
    return { dependencies: [], postInstall: null }
  }
  return invoke<RuntimeDependenciesDto>('list_runtime_dependencies', {
    gpuVendor: gpuVendor ?? null,
  })
}

export async function installDependency(packageId: string): Promise<void> {
  return invoke<void>('install_dependency', { packageId })
}

export async function importDependencyFile(
  packageId: string,
  sourcePath: string,
): Promise<string> {
  return invoke<string>('import_dependency_file', { packageId, sourcePath })
}

export async function runPostInstallHook(): Promise<void> {
  return invoke<void>('run_post_install_hook')
}

export async function startShaderPrep(
  mode: string,
  playWhenDone: boolean,
): Promise<SessionSnapshot> {
  return invoke<SessionSnapshot>('start_shader_prep', { mode, playWhenDone })
}

export async function onSessionLog(handler: (entry: LogEntry) => void): Promise<UnlistenFn> {
  if (!isTauri()) return () => {}
  return listen<LogEntry>('session-log', (event) => handler(event.payload))
}

export async function onSessionState(
  handler: (snap: SessionSnapshot) => void,
): Promise<UnlistenFn> {
  if (!isTauri()) return () => {}
  return listen<SessionSnapshot>('session-state', (event) => handler(event.payload))
}

export async function onIntegrityProgress(
  handler: (p: IntegrityProgress) => void,
): Promise<UnlistenFn> {
  if (!isTauri()) return () => {}
  return listen<IntegrityProgress>('integrity-progress', (event) => handler(event.payload))
}

export async function onIntegrityComplete(
  handler: (r: IntegrityReport) => void,
): Promise<UnlistenFn> {
  if (!isTauri()) return () => {}
  return listen<IntegrityReport>('integrity-complete', (event) => handler(event.payload))
}

export async function onIntegrityError(handler: (err: string) => void): Promise<UnlistenFn> {
  if (!isTauri()) return () => {}
  return listen<string>('integrity-error', (event) => handler(event.payload))
}

export async function onDependencyProgress(
  handler: (p: DependencyProgress) => void,
): Promise<UnlistenFn> {
  if (!isTauri()) return () => {}
  return listen<DependencyProgress>('dependency-progress', (event) => handler(event.payload))
}

export async function onShaderProgress(
  handler: (p: ShaderProgress) => void,
): Promise<UnlistenFn> {
  if (!isTauri()) return () => {}
  return listen<ShaderProgress>('shader-progress', (event) => handler(event.payload))
}
