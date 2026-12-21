<script lang="ts">
    import DateTime from '#comp/formatters/date-time.svelte';
    import TimeAgo from '#comp/formatters/time-ago.svelte';
    import { clock } from '#shared/clock.svelte.ts';

    interface Props {
        value: string;
    }

    let { value }: Props = $props();

    const RELATIVE_TIME_WINDOW_MS = 30 * 60 * 1000;

    const date = $derived(new Date(value));
    const isRecent = $derived(clock.now.getTime() - date.getTime() < RELATIVE_TIME_WINDOW_MS);
    const title = $derived(
        date.toLocaleString(undefined, {
            dateStyle: 'medium',
            timeStyle: 'long'
        })
    );
</script>

{#if isRecent}
    <TimeAgo {value} />
{:else}
    <time datetime={value} {title}><DateTime {value} /></time>
{/if}
