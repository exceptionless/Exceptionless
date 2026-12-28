<script lang="ts">
    import AlarmClock from '@lucide/svelte/icons/alarm-clock';
    import Ban from '@lucide/svelte/icons/ban';
    import CircleCheck from '@lucide/svelte/icons/circle-check';
    import CircleDot from '@lucide/svelte/icons/circle-dot';
    import EyeOff from '@lucide/svelte/icons/eye-off';

    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';

    import type { SnoozePeriod } from './stack-bulk-actions.svelte.ts';

    interface Props {
        onDiscarded: () => void;
        onFixed: () => void;
        onIgnored: () => void;
        onOpen: () => void;
        onSnoozed: (period: SnoozePeriod) => void;
        /** True when the items act on more than one stack; only the tooltips change. */
        plural?: boolean;
    }

    let { onDiscarded, onFixed, onIgnored, onOpen, onSnoozed, plural = false }: Props = $props();

    const target = $derived(plural ? 'these stacks' : 'this stack');
</script>

<!-- The status choices for one stack (the stack page) and for many (the bulk Actions menus), so both look and read the same. -->
<DropdownMenu.Item title={`Mark ${target} as open`} onclick={onOpen}>
    <CircleDot aria-hidden="true" class="text-muted-foreground" />
    Open
</DropdownMenu.Item>
<DropdownMenu.Item title={`Mark ${target} as fixed`} onclick={onFixed}>
    <CircleCheck aria-hidden="true" class="text-muted-foreground" />
    Fixed
</DropdownMenu.Item>
<DropdownMenu.Sub>
    <DropdownMenu.SubTrigger title={`Hide ${target} from reports and mute occurrence notifications`}>
        <AlarmClock aria-hidden="true" class="text-muted-foreground" />
        Snoozed
    </DropdownMenu.SubTrigger>
    <DropdownMenu.SubContent>
        <DropdownMenu.Item onclick={() => onSnoozed('6hours')}>6 Hours</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => onSnoozed('day')}>1 Day</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => onSnoozed('week')}>1 Week</DropdownMenu.Item>
        <DropdownMenu.Item onclick={() => onSnoozed('month')}>1 Month</DropdownMenu.Item>
    </DropdownMenu.SubContent>
</DropdownMenu.Sub>
<DropdownMenu.Item title={`Stop sending occurrence notifications for ${target}`} onclick={onIgnored}>
    <EyeOff aria-hidden="true" class="text-muted-foreground" />
    Ignored
</DropdownMenu.Item>
<DropdownMenu.Item title="All future occurrences will be discarded and will not count against your event limit" onclick={onDiscarded}>
    <Ban aria-hidden="true" class="text-muted-foreground" />
    Discarded
</DropdownMenu.Item>
