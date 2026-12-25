import { invoke, isTauri } from '@tauri-apps/api/core'

export type RuntimeStatusV2 = 'active' | 'down' | 'deprecated' | 'experimental'
export type LaunchModeV2 = 'delegate-launcher' | 'direct-cli' | 'script'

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
}

export interface AppInfo {
  name: string
  version: string
  platform: string
  nativeBackend: boolean
}

export async function getAppInfo(): Promise<AppInfo> {
  if (!isTauri()) {
    return {
      name: 'Beyound Larp',
      version: '0.1.0',
      platform: 'web',
      nativeBackend: false,
    }
  }
  const info = await invoke<{ name: string; version: string; platform: string }>('get_app_info')
  return { ...info, nativeBackend: true }
}

export async function listCatalogV2(): Promise<RuntimeSummaryV2[]> {
  if (!isTauri()) {
    return [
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
      },
    ]
  }
  return invoke<RuntimeSummaryV2[]>('list_catalog_v2')
}

export function isRunningInTauri(): boolean {
  return isTauri()
}
