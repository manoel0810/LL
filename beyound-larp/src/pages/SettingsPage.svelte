<script lang="ts">
  import type {
    AppInfo,
    RuntimeOptionsSchemaDto,
    SelfUpdateInfo,
    WorkspaceState,
  } from '../lib/ipc'
  import { listLocales } from '../lib/i18n'
  import type { ThemeId, ThemeState, ThemeTokenKey } from '../lib/theme'
  import DynamicOptionForm from '../components/DynamicOptionForm.svelte'
  import PaletteStudio from '../components/PaletteStudio.svelte'
  import ComboBox from '../components/ComboBox.svelte'

  export type SettingsSubTab = 'runtime' | 'appearance' | 'general'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    subTab: SettingsSubTab
    themeState: ThemeState
    locale: string
    appInfo: AppInfo
    catalogCount: number
    workspace: WorkspaceState
    runtimeName: string
    vramGb: number
    optionsSchema: RuntimeOptionsSchemaDto | null
    optionsBusy: boolean
    optionsNotice: { kind: 'ok' | 'error'; text: string } | null
    diagBusy: boolean
    diagNotice: { kind: 'ok' | 'error'; text: string } | null
    updateInfo: SelfUpdateInfo | null
    updateBusy: boolean
    updateNotice: { kind: 'ok' | 'error'; text: string } | null
    onSelectPreset: (next: ThemeId) => void
    onChangeToken: (key: ThemeTokenKey, hex: string) => void
    onResetOverrides: () => void
    onSelectLocale: (next: string) => void
    onRevealPath: (path: string) => void
    onSaveOptionValues: (values: Record<string, string>) => void
    onApplyVramPreset: () => void
    onSaveOptionProfile: (name: string, values: Record<string, string>) => void
    onApplyOptionProfile: (name: string) => void
    onDeleteOptionProfile: (name: string) => void
    onExportOptionProfile: (name: string) => Promise<string | null>
    onImportOptionProfile: (rawJson: string) => void
    onExportDiagnostics: () => void
    onCheckSelfUpdate: () => void
    onStageSelfUpdate: () => void
    onApplySelfUpdate: () => void
  }

  let {
    t,
    subTab,
    themeState,
    locale,
    appInfo,
    catalogCount,
    workspace,
    runtimeName,
    vramGb,
    optionsSchema,
    optionsBusy,
    optionsNotice,
    diagBusy,
    diagNotice,
    updateInfo,
    updateBusy,
    updateNotice,
    onSelectPreset,
    onChangeToken,
    onResetOverrides,
    onSelectLocale,
    onRevealPath,
    onSaveOptionValues,
    onApplyVramPreset,
    onSaveOptionProfile,
    onApplyOptionProfile,
    onDeleteOptionProfile,
    onExportOptionProfile,
    onImportOptionProfile,
    onExportDiagnostics,
    onCheckSelfUpdate,
    onStageSelfUpdate,
    onApplySelfUpdate,
  }: Props = $props()

  const locales = listLocales()
</script>

<header class="page-header">
  <div>
    <h1 class="page-title">{t('settings.title')}</h1>
    <p class="page-subtitle">{t('settings.subtitle')}</p>
  </div>
</header>

{#if subTab === 'runtime'}
  <DynamicOptionForm
    {t}
    schema={optionsSchema}
    {runtimeName}
    {vramGb}
    busy={optionsBusy}
    notice={optionsNotice}
    onSaveValues={onSaveOptionValues}
    {onApplyVramPreset}
    onSaveProfile={onSaveOptionProfile}
    onApplyProfile={onApplyOptionProfile}
    onDeleteProfile={onDeleteOptionProfile}
    onExportProfile={onExportOptionProfile}
    onImportProfile={onImportOptionProfile}
  />
{:else if subTab === 'appearance'}
  <PaletteStudio
    {t}
    {themeState}
    {onSelectPreset}
    {onChangeToken}
    {onResetOverrides}
  />
{:else}
  <div class="stack">
    <section class="card">
      <div class="row-between">
        <div>
          <h2 class="runtime-title">{t('settings.language')}</h2>
          <p class="page-subtitle">{t('settings.language_hint')}</p>
        </div>
        <ComboBox
          maxWidth="240px"
          ariaLabel={t('lang.label')}
          value={locale}
          options={locales.map((loc) => ({ value: loc.code, label: loc.nativeName }))}
          onchange={(next) => onSelectLocale(next)}
        />
      </div>
    </section>

    <section class="card">
      <div class="row-between" style="flex-wrap: wrap; gap: 10px;">
        <div>
          <h2 class="runtime-title">{t('diag.title')}</h2>
          <p class="page-subtitle">{t('diag.subtitle')}</p>
        </div>
        <button
          type="button"
          class="btn btn-primary btn-sm"
          disabled={diagBusy}
          onclick={onExportDiagnostics}
        >
          {diagBusy ? t('diag.exporting') : t('diag.export_btn')}
        </button>
      </div>
      {#if diagNotice}
        <div
          class={['notice-bar', diagNotice.kind === 'error' ? 'error' : 'ok']}
          style="margin-top: 10px;"
        >
          {diagNotice.text}
        </div>
      {/if}
    </section>

    <section class="card">
      <div class="row-between" style="flex-wrap: wrap; gap: 10px;">
        <div>
          <h2 class="runtime-title">{t('updater.title')}</h2>
          <p class="page-subtitle">{t('updater.subtitle', { version: appInfo.version })}</p>
        </div>
        <div class="row-wrap">
          <button
            type="button"
            class="btn btn-sm"
            disabled={updateBusy}
            onclick={onCheckSelfUpdate}
          >
            {updateBusy ? t('updater.checking') : t('updater.check_btn')}
          </button>
          {#if updateInfo?.hasUpdate}
            <button
              type="button"
              class="btn btn-sm"
              disabled={updateBusy}
              onclick={onStageSelfUpdate}
            >
              {t('updater.download_only_btn')}
            </button>
            <button
              type="button"
              class="btn btn-primary btn-sm"
              disabled={updateBusy}
              onclick={onApplySelfUpdate}
            >
              {updateBusy
                ? t('updater.applying', { version: updateInfo.latestVersion })
                : t('updater.apply_btn', { version: updateInfo.latestVersion })}
            </button>
          {/if}
        </div>
      </div>

      {#if updateInfo}
        <div class="kv-row" style="margin-top: 8px;">
          <span class="kv-label">{t('updater.latest_label')}</span>
          <span class="kv-value">
            v{updateInfo.latestVersion}
            {#if updateInfo.hasUpdate}
              ({updateInfo.assetName})
            {/if}
          </span>
        </div>
        {#if updateInfo.sha256}
          <div class="kv-row">
            <span class="kv-label">SHA-256</span>
            <span class="step-path">{updateInfo.sha256}</span>
          </div>
        {/if}
      {/if}

      {#if updateNotice}
        <div
          class={['notice-bar', updateNotice.kind === 'error' ? 'error' : 'ok']}
          style="margin-top: 10px;"
        >
          {updateNotice.text}
        </div>
      {/if}
    </section>

    <section class="card">
      <h2 class="runtime-title" style="margin-bottom: 8px;">{t('settings.paths_title')}</h2>
      {#each [
        { label: t('settings.workspace_root'), path: workspace.workspaceRoot },
        { label: t('settings.envs_dir'), path: workspace.environmentsDir },
        { label: t('settings.vault_dir'), path: workspace.vaultDir },
        { label: t('settings.user_catalog_dir'), path: workspace.userCatalogDir },
      ] as row}
        <div class="kv-row">
          <div>
            <div class="kv-label">{row.label}</div>
            <div class="step-path">{row.path}</div>
          </div>
          <button type="button" class="btn btn-sm" onclick={() => onRevealPath(row.path)}>
            {t('settings.open_folder')}
          </button>
        </div>
      {/each}
    </section>

    <section class="card">
      <h2 class="runtime-title" style="margin-bottom: 8px;">{t('settings.runtime_info')}</h2>
      <div class="kv-row">
        <span class="kv-label">{t('settings.version')}</span>
        <span class="kv-value">v{appInfo.version}</span>
      </div>
      <div class="kv-row">
        <span class="kv-label">{t('settings.catalog_count')}</span>
        <span class="kv-value">{catalogCount}</span>
      </div>
      <div class="kv-row">
        <span class="kv-label">{t('settings.backend_mode')}</span>
        <span class="kv-value">
          {appInfo.nativeBackend ? `${t('settings.backend_tauri')} (${appInfo.platform})` : t('settings.backend_preview')}
        </span>
      </div>
    </section>
  </div>
{/if}
