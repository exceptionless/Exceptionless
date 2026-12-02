<script lang="ts">
    import Flag from '@lucide/svelte/icons/flag';
    import FlagOff from '@lucide/svelte/icons/flag-off';
    import Trash from '@lucide/svelte/icons/trash-2';

    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';

    import type { StackBulkActions } from './stack-bulk-actions.svelte.ts';

    import StackStatusMenuItems from './stack-status-menu-items.svelte';

    interface Props {
        actions: StackBulkActions;
        /** Delete is offered on the stacks list only. On the events list, Delete removes events. */
        includeDelete?: boolean;
    }

    let { actions, includeDelete = false }: Props = $props();
</script>

<StackStatusMenuItems
    onDiscarded={() => actions.openDialog('discarded')}
    onFixed={() => actions.openDialog('fixed')}
    onIgnored={() => actions.markIgnored()}
    onOpen={() => actions.markOpen()}
    onSnoozed={(period) => actions.markSnoozed(period)}
    plural
/>
<DropdownMenu.Separator />
<DropdownMenu.Item title="Mark future occurrences of these stacks as critical. Existing events don't change." onclick={() => actions.markCritical(true)}>
    <Flag aria-hidden="true" class="text-muted-foreground" />
    Critical
</DropdownMenu.Item>
<DropdownMenu.Item
    title="Stop marking future occurrences of these stacks as critical. Existing events don't change."
    onclick={() => actions.markCritical(false)}
>
    <FlagOff aria-hidden="true" class="text-muted-foreground" />
    Not Critical
</DropdownMenu.Item>
{#if includeDelete}
    <DropdownMenu.Separator />
    <DropdownMenu.Item onclick={() => actions.openDialog('remove')} title="Delete these stacks and all their events" variant="destructive">
        <Trash aria-hidden="true" />
        Delete
    </DropdownMenu.Item>
{/if}
