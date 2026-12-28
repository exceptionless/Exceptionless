<script lang="ts">
    import type { ElasticsearchSnapshotRetention } from '#features/admin/models.ts';

    import DateTime from '#comp/formatters/date-time.svelte';
    import Duration from '#comp/formatters/duration.svelte';
    import NumberFormatter from '#comp/formatters/number.svelte';
    import TimeAgo from '#comp/formatters/time-ago.svelte';
    import { Muted } from '#comp/typography/index.ts';

    interface Props {
        retention: ElasticsearchSnapshotRetention[] | null | undefined;
    }

    let { retention }: Props = $props();
</script>

{#snippet countLimits({ max_count, min_count }: ElasticsearchSnapshotRetention)}
    {#if min_count && max_count}
        at least <NumberFormatter value={min_count} /> and at most <NumberFormatter value={max_count} />
    {:else if min_count}
        at least <NumberFormatter value={min_count} />
    {:else if max_count}
        at most <NumberFormatter value={max_count} />
    {/if}
{/snippet}

{#if retention}
    {#each retention as group (`${group.repository}/${group.policy ?? ''}`)}
        <Muted>
            {#if !group.policy}
                Snapshots in <strong>{group.repository}</strong> without a retention policy are kept until someone deletes them.
            {:else if group.expire_after_milliseconds}
                <strong>{group.policy}</strong> keeps snapshots for <Duration value={group.expire_after_milliseconds} />.
                {#if group.min_count || group.max_count}
                    It keeps {@render countLimits(group)} snapshots.
                {/if}
            {:else if group.max_count}
                <strong>{group.policy}</strong> keeps {@render countLimits(group)} snapshots.
            {:else}
                <strong>{group.policy}</strong> has no retention period, so its snapshots are kept until someone deletes them.
            {/if}
            {#if group.snapshot_count === 0}
                There are no snapshots yet.
            {:else if group.oldest_snapshot_utc}
                The oldest of <NumberFormatter value={group.snapshot_count} /> current {group.snapshot_count === 1 ? 'snapshot' : 'snapshots'} is from
                <DateTime value={group.oldest_snapshot_utc} /> (<TimeAgo value={group.oldest_snapshot_utc} />).
            {/if}
        </Muted>
    {/each}
{:else}
    <Muted>The snapshot retention policies could not be loaded.</Muted>
{/if}
