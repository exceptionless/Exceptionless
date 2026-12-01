<script lang="ts">
    import type { StackBulkActions } from './stack-bulk-actions.svelte.ts';

    import ConfirmMatchingStacksDialog from './dialogs/confirm-matching-stacks-dialog.svelte';
    import MarkStackDiscardedDialog from './dialogs/mark-stack-discarded-dialog.svelte';
    import MarkStackFixedInVersionDialog from './dialogs/mark-stack-fixed-in-version-dialog.svelte';
    import RemoveStackDialog from './dialogs/remove-stack-dialog.svelte';

    interface Props {
        actions: StackBulkActions;
    }

    let { actions }: Props = $props();
</script>

{#if actions.openDiscarded}
    <MarkStackDiscardedDialog
        bind:open={actions.openDiscarded}
        count={actions.count}
        discard={() => actions.markDiscarded()}
        matchingFilter={actions.matchingFilter}
    />
{/if}
{#if actions.openFixed}
    <MarkStackFixedInVersionDialog
        bind:open={actions.openFixed}
        count={actions.count}
        matchingFilter={actions.matchingFilter}
        save={(version) => actions.markFixed(version)}
    />
{/if}
{#if actions.openRemove}
    <RemoveStackDialog bind:open={actions.openRemove} count={actions.count} matchingFilter={actions.matchingFilter} remove={() => actions.remove()} />
{/if}
{#if actions.openConfirm && actions.pendingConfirm}
    <ConfirmMatchingStacksDialog
        bind:open={actions.openConfirm}
        confirm={() => actions.runPending()}
        count={actions.count}
        detail={actions.pendingConfirm.detail}
        label={actions.pendingConfirm.label}
    />
{/if}
