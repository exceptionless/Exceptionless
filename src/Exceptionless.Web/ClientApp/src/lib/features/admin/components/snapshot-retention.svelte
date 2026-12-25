<script lang="ts">
    import type { ElasticsearchSnapshotRetention } from '#features/admin/models.ts';

    import DateTime from '#comp/formatters/date-time.svelte';
    import TimeAgo from '#comp/formatters/time-ago.svelte';
    import { formatSnapshotRetention } from '#features/admin/elasticsearch-utils.ts';

    interface Props {
        retention: ElasticsearchSnapshotRetention[] | null | undefined;
    }

    let { retention }: Props = $props();
</script>

{#if !retention}
    <p class="text-muted-foreground text-sm">The snapshot retention policies could not be loaded.</p>
{:else if retention.length > 0}
    <ul class="text-muted-foreground space-y-1 text-sm" aria-label="Snapshot retention">
        {#each retention as group (`${group.repository}/${group.policy ?? ''}`)}
            <li>
                {#if group.policy}
                    <span class="text-foreground font-medium">{group.policy}</span>
                    {formatSnapshotRetention(group)}
                {:else}
                    Snapshots in <span class="text-foreground font-medium">{group.repository}</span> without a retention policy are kept until someone deletes them.
                {/if}
                {#if group.snapshot_count === 0}
                    There are no snapshots yet.
                {:else if group.oldest_snapshot_time}
                    The oldest of {group.snapshot_count} current {group.snapshot_count === 1 ? 'snapshot' : 'snapshots'} is from
                    <DateTime value={group.oldest_snapshot_time} /> (<TimeAgo value={group.oldest_snapshot_time} />).
                {/if}
            </li>
        {/each}
    </ul>
{/if}
