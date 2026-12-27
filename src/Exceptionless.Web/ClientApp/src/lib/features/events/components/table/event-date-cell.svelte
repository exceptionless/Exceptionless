<script lang="ts">
    import DateTime from '#comp/formatters/date-time.svelte';
    import TimeAgo from '#comp/formatters/time-ago.svelte';
    import { clock } from '#shared/clock.svelte.ts';
    import { formatTimestampTitle } from '#shared/dates.ts';

    interface Props {
        value: string;
    }

    let { value }: Props = $props();

    // Show relative time for events less than 30 minutes old, then the date and time (#1297).
    const RELATIVE_TIME_WINDOW_MS = 30 * 60 * 1000;

    const date = $derived(new Date(value));
    const isRecent = $derived(clock.now.getTime() - date.getTime() < RELATIVE_TIME_WINDOW_MS);
    const title = $derived(formatTimestampTitle(value));
</script>

{#if isRecent}
    <TimeAgo {value} />
{:else}
    <time datetime={value} {title}><DateTime {value} /><span class="sr-only"> ({title})</span></time>
{/if}
