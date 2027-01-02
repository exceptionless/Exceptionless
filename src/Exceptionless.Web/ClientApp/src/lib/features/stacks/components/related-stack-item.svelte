<script lang="ts">
    import type { Snippet } from 'svelte';

    import { resolve } from '$app/paths';

    import Number from '#comp/formatters/number.svelte';
    import TimeAgo from '#comp/formatters/time-ago.svelte';
    import { A } from '#comp/typography/index.ts';

    import type { RelatedStack } from '../models';

    import StackStatusBadge from './stack-status-badge.svelte';

    interface Props {
        actions?: Snippet;
        /** Set when the stack can't be opened: a merged stack's link leads to the one it was merged into. */
        plain?: boolean;
        reasons?: string[];
        stack: RelatedStack;
    }

    let { actions, plain = false, reasons = [], stack }: Props = $props();
</script>

<div class="flex flex-wrap items-start justify-end gap-x-3 gap-y-2">
    <div class="min-w-48 flex-1">
        {#if plain}
            <div class="line-clamp-2 text-sm font-medium wrap-anywhere" title={stack.title}>{stack.title}</div>
        {:else}
            <A
                class="line-clamp-2 text-sm font-medium wrap-anywhere"
                href={resolve('/(app)/stack/[stackId=objectid]', {
                    stackId: stack.id
                })}
                title={stack.title}
            >
                {stack.title}
            </A>
        {/if}
        <div class="text-muted-foreground flex flex-wrap items-center gap-x-1.5 text-xs">
            {#if stack.status !== 'open'}<StackStatusBadge status={stack.status} />{/if}
            <span><Number value={stack.total_occurrences} /> {stack.total_occurrences === 1 ? 'event' : 'events'}</span>
            <span aria-hidden="true">·</span>
            <span>last <TimeAgo value={stack.last_occurrence} /></span>
        </div>
        {#if reasons.length > 0}
            <div class="text-xs wrap-anywhere">{reasons.join(' · ')}</div>
        {/if}
    </div>
    {#if actions}
        <div class="flex shrink-0 items-center gap-1">{@render actions()}</div>
    {/if}
</div>
