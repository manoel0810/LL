<script lang="ts">
  import type { LogEntry } from '../lib/ipc'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    logs: LogEntry[]
    logPath: string | null
    onClear: () => void
    onOpenLogsFolder: () => void
  }

  let { t, logs, logPath, onClear, onOpenLogsFolder }: Props = $props()

  let filterText = $state('')
  let copied = $state(false)

  const filteredLogs = $derived(
    filterText.trim()
      ? logs.filter((entry) =>
          entry.line.toLowerCase().includes(filterText.trim().toLowerCase()),
        )
      : logs,
  )

  async function copyLogs() {
    const text = filteredLogs.map((l) => `[${l.stream}] ${l.line}`).join('\n')
    try {
      await navigator.clipboard.writeText(text)
      copied = true
      setTimeout(() => (copied = false), 1500)
    } catch {
      // Clipboard may be unavailable in restricted contexts.
    }
  }
</script>

<header class="page-header">
  <div>
    <h1 class="page-title">{t('logs.title')}</h1>
    <p class="page-subtitle">{t('logs.subtitle')}</p>
  </div>
  <div class="row-wrap">
    <input
      type="text"
      class="input"
      placeholder={t('logs.filter_placeholder')}
      bind:value={filterText}
    />
    <button type="button" class="btn btn-sm" onclick={copyLogs}>
      {copied ? t('logs.copied') : t('logs.copy')}
    </button>
    <button type="button" class="btn btn-sm" onclick={onClear}>
      {t('logs.clear')}
    </button>
    {#if logPath}
      <button type="button" class="btn btn-sm" onclick={onOpenLogsFolder}>
        {t('logs.open_file')}
      </button>
    {/if}
  </div>
</header>

{#if filteredLogs.length === 0}
  <div class="empty-box">{t('logs.empty')}</div>
{:else}
  <div class="log-panel">
    {#each filteredLogs as entry}
      <div class="log-line">
        <span class={['log-stream', entry.stream]}>{entry.stream}</span>
        <span>{entry.line}</span>
      </div>
    {/each}
  </div>
{/if}
