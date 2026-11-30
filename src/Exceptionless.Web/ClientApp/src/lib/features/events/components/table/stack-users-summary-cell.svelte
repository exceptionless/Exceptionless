<script lang="ts">
    import type { StackSummaryModel, SummaryModel, SummaryTemplateKeys } from '../summary/index';

    interface Props {
        summary: SummaryModel<SummaryTemplateKeys>;
    }

    const countFormat = new Intl.NumberFormat();
    const compactCountFormat = new Intl.NumberFormat(undefined, {
        notation: 'compact'
    });
    const percentFormat = new Intl.NumberFormat(undefined, {
        maximumFractionDigits: 1,
        style: 'percent'
    });

    let { summary }: Props = $props();
    let source = $derived(summary as StackSummaryModel<SummaryTemplateKeys>);
    let users = $derived(source.users ?? 0);
    let totalUsers = $derived(source.total_users ?? 0);
    let title = $derived(
        totalUsers > 0
            ? `${countFormat.format(users)} of ${countFormat.format(totalUsers)} users (${percentFormat.format(users / totalUsers)})`
            : `${countFormat.format(users)} users`
    );
</script>

<!-- A count reads well whether or not the project tracks users; a share of a large total rounds to 0.0% and says nothing. -->
{#if users > 0}
    <abbr class="tabular-nums no-underline" {title}>{compactCountFormat.format(users)}</abbr>
{:else}
    <span class="text-muted-foreground" title="No users were identified on these events.">—</span>
{/if}
