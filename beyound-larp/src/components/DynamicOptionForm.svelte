<script lang="ts">
  import type { DynamicOptionItem, RuntimeOptionsSchemaDto } from '../lib/ipc'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    schema: RuntimeOptionsSchemaDto | null
    runtimeName: string
    vramGb: number
    busy: boolean
    notice: { kind: 'ok' | 'error'; text: string } | null
    onSaveValues: (values: Record<string, string>) => void
    onApplyVramPreset: () => void
    onSaveProfile: (name: string, values: Record<string, string>) => void
    onApplyProfile: (name: string) => void
    onDeleteProfile: (name: string) => void
    onExportProfile: (name: string) => Promise<string | null>
    onImportProfile: (rawJson: string) => void
  }

  let {
    t,
    schema,
    runtimeName,
    vramGb,
    busy,
    notice,
    onSaveValues,
    onApplyVramPreset,
    onSaveProfile,
    onApplyProfile,
    onDeleteProfile,
    onExportProfile,
    onImportProfile,
  }: Props = $props()

  let search = $state('')
  let onlyChanged = $state(false)
  let draftValues = $state<Record<string, string>>({})
  let newProfileName = $state('')
  let exportedJson = $state<string | null>(null)
  let importBuffer = $state('')
  let showImportBox = $state(false)

  $effect(() => {
    const next: Record<string, string> = {}
    for (const opt of schema?.options ?? []) {
      next[opt.id] = opt.currentValue
    }
    draftValues = next
  })

  function optionLabel(opt: DynamicOptionItem): string {
    if (!opt.labelIsKey) return opt.label
    const translated = t(opt.label)
    return translated.startsWith('[missing:') ? opt.id : translated
  }

  function isDependencyMet(opt: DynamicOptionItem): boolean {
    if (!opt.dependsOnId) return true
    const current = draftValues[opt.dependsOnId] ?? ''
    if (opt.dependsOnEquals === null || opt.dependsOnEquals === '') {
      return current === 'true' || current === '1'
    }
    return current.toLowerCase() === opt.dependsOnEquals.toLowerCase()
  }

  const filteredOptions = $derived(
    (schema?.options ?? []).filter((opt) => {
      if (!isDependencyMet(opt)) return false
      const cur = draftValues[opt.id] ?? opt.currentValue
      if (onlyChanged && cur === opt.defaultValue) return false
      const q = search.trim().toLowerCase()
      if (!q) return true
      return (
        opt.id.toLowerCase().includes(q) ||
        optionLabel(opt).toLowerCase().includes(q) ||
        opt.section.toLowerCase().includes(q) ||
        opt.tab.toLowerCase().includes(q)
      )
    }),
  )

  const changedCount = $derived(
    (schema?.options ?? []).filter((opt) => {
      const cur = draftValues[opt.id] ?? opt.currentValue
      return cur !== opt.defaultValue
    }).length,
  )

  function updateDraft(id: string, value: string) {
    draftValues = { ...draftValues, [id]: value }
  }

  function handleSave() {
    onSaveValues({ ...draftValues })
  }

  function handleCreateProfile() {
    const name = newProfileName.trim()
    if (!name) return
    onSaveProfile(name, { ...draftValues })
    newProfileName = ''
  }

  async function handleExport(name: string) {
    const json = await onExportProfile(name)
    if (json) {
      exportedJson = json
      try {
        await navigator.clipboard.writeText(json)
      } catch {
        // Ignore clipboard errors.
      }
    }
  }

  function handleImportSubmit() {
    if (!importBuffer.trim()) return
    onImportProfile(importBuffer.trim())
    importBuffer = ''
    showImportBox = false
  }
</script>

<div class="stack">
  {#if !schema}
    <div class="empty-box">
      <h3>{t('options.no_runtime_title')}</h3>
      <p>{t('options.no_runtime_hint')}</p>
    </div>
  {:else}
    {#if schema.managedByNativeLauncher && !schema.usingFallback}
      <div class="notice-bar">
        {t('options.native_launcher_banner', { runtime: runtimeName })}
      </div>
    {/if}

    {#if notice}
      <div class={['notice-bar', notice.kind === 'error' ? 'error' : 'ok']}>
        {notice.text}
      </div>
    {/if}

    <section class="card">
      <div class="row-between" style="flex-wrap: wrap; gap: 10px; margin-bottom: 12px;">
        <div>
          <h2 class="runtime-title">{t('options.title', { runtime: runtimeName })}</h2>
          <p class="page-subtitle">
            {schema.hasExternalSchema ? t('options.external_active') : t('options.manifest_active')}
          </p>
        </div>
        <div class="row-wrap">
          <button
            type="button"
            class="btn btn-sm"
            disabled={busy || schema.options.length === 0}
            onclick={onApplyVramPreset}
          >
            {t('options.apply_vram_preset', { vram: vramGb.toFixed(0) })}
          </button>
          <button
            type="button"
            class="btn btn-primary btn-sm"
            disabled={busy || schema.options.length === 0}
            onclick={handleSave}
          >
            {t('options.save')}
          </button>
        </div>
      </div>

      <div class="row-between" style="flex-wrap: wrap; gap: 10px;">
        <input
          type="search"
          class="input"
          style="flex: 1; min-width: 200px;"
          placeholder={t('options.search_placeholder')}
          bind:value={search}
        />
        <label class="toggle-row">
          <input type="checkbox" bind:checked={onlyChanged} />
          <span>{t('options.only_changed', { count: changedCount })}</span>
        </label>
      </div>
    </section>

    <section class="card">
      <div class="row-between" style="margin-bottom: 10px;">
        <h2 class="runtime-title">{t('options.profiles_title')}</h2>
        <button
          type="button"
          class="btn btn-sm"
          onclick={() => (showImportBox = !showImportBox)}
        >
          {t('options.import_profile')}
        </button>
      </div>

      <div class="row-wrap" style="margin-bottom: 12px;">
        <input
          type="text"
          class="input"
          style="flex: 1; min-width: 180px;"
          placeholder={t('options.profile_placeholder')}
          bind:value={newProfileName}
        />
        <button
          type="button"
          class="btn btn-sm"
          disabled={busy || !newProfileName.trim()}
          onclick={handleCreateProfile}
        >
          {t('options.save_profile')}
        </button>
      </div>

      {#if showImportBox}
        <div class="stack" style="margin-bottom: 12px;">
          <textarea
            class="input"
            rows="4"
            style="height: auto; padding: 8px 10px; font-family: var(--font-mono);"
            placeholder={t('options.import_placeholder')}
            bind:value={importBuffer}
          ></textarea>
          <div class="row-wrap">
            <button
              type="button"
              class="btn btn-primary btn-sm"
              disabled={!importBuffer.trim()}
              onclick={handleImportSubmit}
            >
              {t('options.confirm_import')}
            </button>
          </div>
        </div>
      {/if}

      {#if schema.profiles.length === 0}
        <p class="page-subtitle">{t('options.profiles_empty')}</p>
      {:else}
        <div class="stack" style="gap: 6px;">
          {#each schema.profiles as prof}
            <div class="kv-row">
              <div>
                <div class="kv-value">{prof.name}</div>
                <div class="step-path">
                  {t('options.profile_keys', { count: Object.keys(prof.values).length })}
                </div>
              </div>
              <div class="row-wrap">
                <button type="button" class="btn btn-sm" onclick={() => onApplyProfile(prof.name)}>
                  {t('options.apply_profile')}
                </button>
                <button type="button" class="btn btn-sm" onclick={() => handleExport(prof.name)}>
                  {t('options.export_profile')}
                </button>
                <button type="button" class="btn btn-sm" onclick={() => onDeleteProfile(prof.name)}>
                  {t('saves.delete_profile')}
                </button>
              </div>
            </div>
          {/each}
        </div>
      {/if}

      {#if exportedJson}
        <div class="stack" style="margin-top: 10px;">
          <div class="kv-label">{t('options.exported_preview')}</div>
          <pre class="code-preview" style="margin: 0; white-space: pre-wrap;">{exportedJson}</pre>
        </div>
      {/if}
    </section>

    <section class="card">
      {#if filteredOptions.length === 0}
        <p class="page-subtitle">{t('options.empty')}</p>
      {:else}
        {#each filteredOptions as opt}
          <div class="kv-row" style="gap: 14px;">
            <div style="min-width: 0; flex: 1;">
              <div class="row-wrap" style="gap: 6px;">
                <span class="check-title">{optionLabel(opt)}</span>
                <span class="badge">{opt.targetKind}</span>
                {#if opt.source === 'external'}
                  <span class="badge badge-warn">{t('options.source_external')}</span>
                {/if}
                {#if (draftValues[opt.id] ?? opt.currentValue) !== opt.defaultValue}
                  <span class="badge badge-ok">{t('options.changed_badge')}</span>
                {/if}
              </div>
              <div class="step-path">
                {opt.tab} / {opt.section} · {opt.id}
                {#if opt.cardHint}
                  · {opt.cardHint}
                {/if}
              </div>
            </div>

            <div style="min-width: 190px;">
              {#if opt.type === 'bool'}
                <label class="toggle-row" style="justify-content: flex-end;">
                  <input
                    type="checkbox"
                    checked={(draftValues[opt.id] ?? opt.currentValue) === 'true' ||
                      (draftValues[opt.id] ?? opt.currentValue) === '1'}
                    onchange={(e) =>
                      updateDraft(
                        opt.id,
                        (e.currentTarget as HTMLInputElement).checked ? 'true' : 'false',
                      )}
                  />
                  <span>
                    {(draftValues[opt.id] ?? opt.currentValue) === 'true' ||
                    (draftValues[opt.id] ?? opt.currentValue) === '1'
                      ? t('options.bool_on')
                      : t('options.bool_off')}
                  </span>
                </label>
              {:else if opt.type === 'enum' && opt.choices.length > 0}
                <select
                  class="select"
                  value={draftValues[opt.id] ?? opt.currentValue}
                  onchange={(e) =>
                    updateDraft(opt.id, (e.currentTarget as HTMLSelectElement).value)}
                >
                  {#each opt.choices as choice}
                    <option value={choice}>{choice}</option>
                  {/each}
                </select>
              {:else if opt.type === 'int'}
                <input
                  type="number"
                  class="input"
                  style="width: 100%;"
                  min={opt.min ?? undefined}
                  max={opt.max ?? undefined}
                  value={draftValues[opt.id] ?? opt.currentValue}
                  oninput={(e) =>
                    updateDraft(opt.id, (e.currentTarget as HTMLInputElement).value)}
                />
              {:else}
                <input
                  type="text"
                  class="input"
                  style="width: 100%;"
                  value={draftValues[opt.id] ?? opt.currentValue}
                  oninput={(e) =>
                    updateDraft(opt.id, (e.currentTarget as HTMLInputElement).value)}
                />
              {/if}
            </div>
          </div>
        {/each}
      {/if}
    </section>
  {/if}
</div>
