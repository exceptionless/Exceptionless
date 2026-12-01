<script lang="ts">
    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';

    import type { StackBulkActions } from './stack-bulk-actions.svelte.ts';

    interface Props {
        actions: StackBulkActions;
        /** Delete is offered on the stacks list only. On the events list, Delete removes events. */
        includeDelete?: boolean;
    }

    let { actions, includeDelete = false }: Props = $props();
</script>

<DropdownMenu.Item title="Mark stacks as open" onclick={() => actions.markOpen()}>Mark Open</DropdownMenu.Item>
<DropdownMenu.Item title="Mark stacks as fixed" onclick={() => actions.openDialog('fixed')}>Mark Fixed</DropdownMenu.Item>
<DropdownMenu.Sub>
    <DropdownMenu.SubTrigger title="Hide stacks from reports and mutes occurrence notifications">Mark Snoozed</DropdownMenu.SubTrigger>
    <DropdownMenu.SubContent>
        <DropdownMenu.Item onclick={() => actions.markSnoozed('6hours')}>6 Hours</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => actions.markSnoozed('day')}>1 Day</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => actions.markSnoozed('week')}>1 Week</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => actions.markSnoozed('month')}>1 Month</DropdownMenu.Item>
    </DropdownMenu.SubContent>
</DropdownMenu.Sub>
<DropdownMenu.Item title="Stop sending occurrence notifications for these stacks" onclick={() => actions.markIgnored()}>Mark Ignored</DropdownMenu.Item>
<DropdownMenu.Item title="All future occurrences will be discarded and will not count against your event limit" onclick={() => actions.openDialog('discarded')}
    >Mark Discarded</DropdownMenu.Item
>
<DropdownMenu.Separator />
<DropdownMenu.Item title="Mark future occurrences of these stacks as critical. Existing events don't change." onclick={() => actions.markCritical(true)}
    >Mark Critical</DropdownMenu.Item
>
<DropdownMenu.Item
    title="Stop marking future occurrences of these stacks as critical. Existing events don't change."
    onclick={() => actions.markCritical(false)}>Mark Not Critical</DropdownMenu.Item
>
{#if includeDelete}
    <DropdownMenu.Separator />
    <DropdownMenu.Item onclick={() => actions.openDialog('remove')} class="text-destructive" title="Delete stacks">Delete</DropdownMenu.Item>
{/if}
