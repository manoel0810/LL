<script lang="ts">
  import { onDestroy, tick } from 'svelte'

  export interface ComboOption {
    value: string
    label: string
    dotColor?: string
  }

  interface Props {
    options: ComboOption[]
    value: string
    ariaLabel?: string
    id?: string
    compact?: boolean
    maxWidth?: string
    disabled?: boolean
    onchange: (next: string) => void
  }

  let {
    options,
    value,
    ariaLabel,
    id,
    compact = false,
    maxWidth,
    disabled = false,
    onchange,
  }: Props = $props()

  const generatedId = $props.id()
  const listboxId = $derived(`${id ?? generatedId}-listbox`)
  let rootEl = $state<HTMLDivElement | null>(null)
  let menuEl = $state<HTMLUListElement | null>(null)
  let open = $state(false)
  let openUp = $state(false)
  let highlightedIndex = $state(-1)

  const selectedOption = $derived(options.find((o) => o.value === value) ?? options[0] ?? null)

  function syncOpenDirection() {
    if (!rootEl) return
    const rect = rootEl.getBoundingClientRect()
    const spaceBelow = window.innerHeight - rect.bottom
    openUp = spaceBelow < 240 && rect.top > spaceBelow
  }

  function closeMenu() {
    open = false
    highlightedIndex = -1
  }

  function handleOutsideClick(event: MouseEvent) {
    if (!open || !rootEl) return
    if (!rootEl.contains(event.target as Node)) {
      closeMenu()
    }
  }

  function handleWindowResize() {
    if (open) syncOpenDirection()
  }

  async function toggleOpen() {
    if (disabled || options.length === 0) return
    if (open) {
      closeMenu()
      return
    }
    syncOpenDirection()
    const currentIdx = options.findIndex((o) => o.value === value)
    highlightedIndex = currentIdx >= 0 ? currentIdx : 0
    open = true
    await tick()
    scrollHighlightedIntoView()
  }

  function selectOption(opt: ComboOption) {
    closeMenu()
    if (opt.value !== value) {
      onchange(opt.value)
    }
  }

  function scrollHighlightedIntoView() {
    if (!menuEl || highlightedIndex < 0) return
    const item = menuEl.children[highlightedIndex] as HTMLElement | undefined
    item?.scrollIntoView({ block: 'nearest' })
  }

  async function handleKeydown(event: KeyboardEvent) {
    if (disabled || options.length === 0) return
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault()
        if (!open) {
          await toggleOpen()
        } else {
          highlightedIndex = (highlightedIndex + 1) % options.length
          scrollHighlightedIntoView()
        }
        break
      case 'ArrowUp':
        event.preventDefault()
        if (!open) {
          await toggleOpen()
        } else {
          highlightedIndex = (highlightedIndex - 1 + options.length) % options.length
          scrollHighlightedIntoView()
        }
        break
      case 'Enter':
      case ' ':
        event.preventDefault()
        if (!open) {
          await toggleOpen()
        } else if (highlightedIndex >= 0 && options[highlightedIndex]) {
          selectOption(options[highlightedIndex])
        }
        break
      case 'Escape':
        if (open) {
          event.preventDefault()
          closeMenu()
        }
        break
      case 'Tab':
        if (open) closeMenu()
        break
    }
  }

  $effect(() => {
    if (open) {
      document.addEventListener('mousedown', handleOutsideClick, true)
      window.addEventListener('resize', handleWindowResize)
    } else {
      document.removeEventListener('mousedown', handleOutsideClick, true)
      window.removeEventListener('resize', handleWindowResize)
    }
  })

  onDestroy(() => {
    document.removeEventListener('mousedown', handleOutsideClick, true)
    window.removeEventListener('resize', handleWindowResize)
  })
</script>

<div
  class="combo"
  style={maxWidth ? `max-width: ${maxWidth}` : undefined}
  bind:this={rootEl}
>
  <button
    {id}
    type="button"
    class={['combo-trigger', compact && 'compact', open && 'open']}
    role="combobox"
    aria-haspopup="listbox"
    aria-expanded={open}
    aria-controls={listboxId}
    aria-label={ariaLabel}
    {disabled}
    onclick={toggleOpen}
    onkeydown={handleKeydown}
  >
    <span class="combo-label">
      {#if selectedOption?.dotColor}
        <span class="swatch-dot" style={`background: ${selectedOption.dotColor}`}></span>
      {/if}
      <span class="combo-text">{selectedOption?.label ?? ''}</span>
    </span>
    <svg
      class="combo-chevron"
      viewBox="0 0 16 16"
      width="14"
      height="14"
      fill="none"
      aria-hidden="true"
    >
      <path
        d="M4 6l4 4 4-4"
        stroke="currentColor"
        stroke-width="1.8"
        stroke-linecap="round"
        stroke-linejoin="round"
      />
    </svg>
  </button>

  {#if open}
    <ul
      id={listboxId}
      class={['combo-menu', openUp && 'open-up']}
      role="listbox"
      aria-label={ariaLabel}
      bind:this={menuEl}
    >
      {#each options as opt, i}
        <li role="none">
          <button
            type="button"
            class={[
              'combo-option',
              opt.value === value && 'selected',
              i === highlightedIndex && 'highlighted',
            ]}
            role="option"
            aria-selected={opt.value === value}
            onmouseenter={() => (highlightedIndex = i)}
            onclick={() => selectOption(opt)}
          >
            <span class="combo-label">
              {#if opt.dotColor}
                <span class="swatch-dot" style={`background: ${opt.dotColor}`}></span>
              {/if}
              <span class="combo-text">{opt.label}</span>
            </span>
            {#if opt.value === value}
              <svg
                class="combo-check"
                viewBox="0 0 16 16"
                width="14"
                height="14"
                fill="none"
                aria-hidden="true"
              >
                <path
                  d="M3.5 8.5l3 3 6-6.5"
                  stroke="currentColor"
                  stroke-width="2"
                  stroke-linecap="round"
                  stroke-linejoin="round"
                />
              </svg>
            {/if}
          </button>
        </li>
      {/each}
    </ul>
  {/if}
</div>
