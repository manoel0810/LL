import { invoke, isTauri } from '@tauri-apps/api/core'
import { listen, type UnlistenFn } from '@tauri-apps/api/event'

export type RuntimeStatusV2 = 'active' | 'down' | 'deprecated' | 'experimental'
export type LaunchModeV2 = 'delegate-launcher' | 'direct-cli' | 'script'
export type CatalogOrigin = 'bundled' | 'remote' | 'user' | 'user-legacy-v1'
export type SaveMode = 'vault' | 'isolated'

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
