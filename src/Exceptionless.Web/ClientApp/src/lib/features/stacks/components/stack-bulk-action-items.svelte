<script lang="ts">
    import AlarmClock from '@lucide/svelte/icons/alarm-clock';
    import Ban from '@lucide/svelte/icons/ban';
    import CircleCheck from '@lucide/svelte/icons/circle-check';
    import EyeOff from '@lucide/svelte/icons/eye-off';
    import Flag from '@lucide/svelte/icons/flag';
    import FlagOff from '@lucide/svelte/icons/flag-off';
    import RotateCcw from '@lucide/svelte/icons/rotate-ccw';
    import Trash from '@lucide/svelte/icons/trash-2';

    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';

    import type { StackBulkActions } from './stack-bulk-actions.svelte.ts';

    interface Props {
        actions: StackBulkActions;
        /** Delete is offered on the stacks list only. On the events list, Delete removes events. */
        includeDelete?: boolean;
    }

    let { actions, includeDelete = false }: Props = $props();

    const iconClass = 'text-muted-foreground';
</script>

<DropdownMenu.Item title="Mark stacks as open" onclick={() => actions.markOpen()}>
    <RotateCcw aria-hidden="true" class={iconClass} />
    Mark Open
</DropdownMenu.Item>
<DropdownMenu.Item title="Mark stacks as fixed" onclick={() => actions.openDialog('fixed')}>
    <CircleCheck aria-hidden="true" class={iconClass} />
    Mark Fixed
</DropdownMenu.Item>
<DropdownMenu.Sub>
    <DropdownMenu.SubTrigger title="Hide stacks from reports and mute occurrence notifications">
        <AlarmClock aria-hidden="true" class={iconClass} />
        Snooze
    </DropdownMenu.SubTrigger>
    <DropdownMenu.SubContent>
        <DropdownMenu.Item onclick={() => actions.markSnoozed('6hours')}>6 Hours</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => actions.markSnoozed('day')}>1 Day</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => actions.markSnoozed('week')}>1 Week</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => actions.markSnoozed('month')}>1 Month</DropdownMenu.Item>
    </DropdownMenu.SubContent>
</DropdownMenu.Sub>
<DropdownMenu.Item title="Stop sending occurrence notifications for these stacks" onclick={() => actions.markIgnored()}>
    <EyeOff aria-hidden="true" class={iconClass} />
    Mark Ignored
</DropdownMenu.Item>
<DropdownMenu.Item title="All future occurrences will be discarded and will not count against your event limit" onclick={() => actions.openDialog('discarded')}>
    <Ban aria-hidden="true" class={iconClass} />
    Mark Discarded
</DropdownMenu.Item>
<DropdownMenu.Separator />
<DropdownMenu.Item title="Mark future occurrences of these stacks as critical. Existing events don't change." onclick={() => actions.markCritical(true)}>
    <Flag aria-hidden="true" class={iconClass} />
    Mark Critical
</DropdownMenu.Item>
<DropdownMenu.Item
    title="Stop marking future occurrences of these stacks as critical. Existing events don't change."
    onclick={() => actions.markCritical(false)}
>
    <FlagOff aria-hidden="true" class={iconClass} />
    Mark Not Critical
</DropdownMenu.Item>
{#if includeDelete}
    <DropdownMenu.Separator />
    <DropdownMenu.Item onclick={() => actions.openDialog('remove')} title="Delete stacks" variant="destructive">
        <Trash aria-hidden="true" />
        Delete
    </DropdownMenu.Item>
{/if}
