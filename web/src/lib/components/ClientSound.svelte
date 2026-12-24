<script lang="ts">
  // The accept sound may be stuck in the client (SPEC "Auto-accept"): mute the client, or undo that. Nothing to see otherwise.
  import { live } from '../live.svelte'

  let { panel = false }: { panel?: boolean } = $props()
  const muted = $derived(live.now.clientSound === 'muted')
  let busy = $state(false)
  let err = $state('')

  async function toggle() {
    busy = true
    err = (await live.act(muted ? '/client-sound/unmute' : '/client-sound/mute')) ?? ''
    busy = false
  }
</script>

{#if live.now.clientSound !== 'ok'}
  <div class="sound" class:panel>
    <span role="status">{err || (muted ? 'Muted for this game.' : 'Accept sound stuck?')}</span>
    <button type="button" class={panel ? (muted ? 'quiet' : '') : muted ? 'btn btn-ghost' : 'btn btn-primary'} disabled={busy} onclick={toggle}>{muted ? 'Unmute' : 'Mute client'}</button>
  </div>
{/if}

<style>
  .sound { position: relative; display: flex; align-items: center; gap: 12px; margin: 10px 0; padding: 10px 12px 10px 14px; border: 1px solid var(--g-line); border-radius: 14px; background: rgba(10, 18, 32, .82); font-size: 14px; }
  .sound span { flex: 1; }
  .sound button { flex: none; width: auto; min-height: 44px; padding: 0 16px; white-space: nowrap; }
  .sound.panel { gap: 10px; margin: 0; padding: 8px 12px; border: 0; border-bottom: 1px solid var(--g-line); border-radius: 0; background: var(--l-band); font-size: 12px; }
  .sound.panel button { min-height: 28px; padding: 0 12px; }
</style>
