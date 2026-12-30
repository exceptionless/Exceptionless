<script lang="ts">
    import TimeAgo from '#comp/formatters/time-ago.svelte';
    import { clock } from '#shared/clock.svelte.ts';
    import { type DateFormat, formatCompactDateTime, formatFullDateTime, formatTimestampTitle } from '#shared/dates.ts';

    interface Props {
        format?: DateFormat;
        value: string;
    }

    let { format = 'relative', value }: Props = $props();

    // Auto shows relative time for dates less than 30 minutes old, then the date and time (#1297).
    const RELATIVE_TIME_WINDOW_MS = 30 * 60 * 1000;

    const date = $derived(new Date(value));
    const isRelative = $derived(format === 'relative' || (format === 'auto' && clock.now.getTime() - date.getTime() < RELATIVE_TIME_WINDOW_MS));
    const text = $derived(format === 'full' ? formatFullDateTime(date) : formatCompactDateTime(date, clock.now));
    const title = $derived(formatTimestampTitle(value));
</script>

{#if isRelative}
    <TimeAgo {value} />
{:else}
    <time datetime={value} {title}>{text}<span class="sr-only"> ({title})</span></time>
{/if}
