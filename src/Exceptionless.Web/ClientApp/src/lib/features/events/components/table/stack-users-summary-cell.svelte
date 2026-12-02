<script lang="ts">
    import Number from '#comp/formatters/number.svelte';
    import Percentage from '#comp/formatters/percentage.svelte';
    import Muted from '#comp/typography/muted.svelte';
    import * as Tooltip from '#comp/ui/tooltip/index.ts';

    import type { StackSummaryModel, SummaryModel, SummaryTemplateKeys } from '../summary/index';

    interface Props {
        summary: SummaryModel<SummaryTemplateKeys>;
    }

    let { summary }: Props = $props();
    let source = $derived(summary as StackSummaryModel<SummaryTemplateKeys>);
    let users = $derived(source.users ?? 0);
    let totalUsers = $derived(source.total_users ?? 0);
</script>

<!-- A count reads well whether or not the project tracks users; a share of a large total rounds to 0.0% and says nothing. -->
{#if users > 0}
    <Tooltip.Root>
        <Tooltip.Trigger class="cursor-default tabular-nums">
            <Number
                value={users}
                formatOptions={{
                    maximumFractionDigits: 1,
                    notation: 'compact'
                }}
            />
        </Tooltip.Trigger>
        <Tooltip.Content>
            {#if totalUsers > 0}
                <Number value={users} /> of <Number value={totalUsers} /> users (<Percentage percent={(users / totalUsers) * 100.0} />)
            {:else}
                <Number value={users} /> users
            {/if}
        </Tooltip.Content>
    </Tooltip.Root>
{:else}
    <Muted title="No users were identified on these events.">—</Muted>
{/if}
