<script lang="ts">
  import type { RemediationPlan } from '../lib/ipc'

  interface Props {
    t: (key: string, params?: Record<string, string | number>) => string
    plan: RemediationPlan
    busy: boolean
    onCancel: () => void
    onConfirm: () => void
  }

  let { t, plan, busy, onCancel, onConfirm }: Props = $props()

  function translateOrFallback(key: string, fallback: string): string {
    const out = t(key)
    return out.startsWith('[missing:') ? fallback : out
  }
</script>

<div class="modal-backdrop" role="presentation">
  <div class="modal-card" role="dialog" aria-modal="true" aria-labelledby="remediation-title">
    <div class="row-between">
      <h2 id="remediation-title" class="runtime-title">{t('system.modal.title')}</h2>
      {#if plan.requiresElevation}
        <span class="badge badge-warn">UAC</span>
      {/if}
    </div>

    <div>
      <div class="check-title">{translateOrFallback(plan.titleKey, plan.title)}</div>
      <p class="page-subtitle">{translateOrFallback(plan.explanationKey, plan.explanation)}</p>
    </div>

    {#if plan.requiresElevation}
      <div class="notice-bar">{t('system.modal.uac')}</div>
    {/if}

    <div class="code-preview">{plan.commandPreview}</div>

    <div class="row-between">
      <button type="button" class="btn" disabled={busy} onclick={onCancel}>
        {t('system.modal.cancel')}
      </button>
      <button type="button" class="btn btn-primary" disabled={busy} onclick={onConfirm}>
        {t('system.modal.apply')}
      </button>
    </div>
  </div>
</div>
