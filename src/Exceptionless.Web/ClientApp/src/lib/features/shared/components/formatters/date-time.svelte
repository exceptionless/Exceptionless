<script lang="ts">
    import { formatFullDateTime } from '#shared/dates.ts';

    interface Props {
        value: Date | string | undefined;
    }

    let { value }: Props = $props();
</script>

{#if value}
    {formatFullDateTime(new Date(value))}
{/if}
