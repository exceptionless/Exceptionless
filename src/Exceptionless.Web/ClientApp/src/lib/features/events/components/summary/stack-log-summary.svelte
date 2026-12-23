<script lang="ts">
    import type { StackStatus } from '#features/stacks/models.ts';

    import { A } from '#comp/typography/index.ts';
    import StackStatusBadge from '#features/stacks/components/stack-status-badge.svelte';

    import { buildStackDetailsHref, type StackSummaryModel, type SummaryModel, type SummaryTemplateKeys } from './index';

    interface Props {
        badgeStatus: StackStatus;
        showBadge: boolean;
        showType: boolean;
        summary: SummaryModel<SummaryTemplateKeys>;
    }

    let { badgeStatus, showBadge, showType, summary }: Props = $props();
    let source = $derived(summary as StackSummaryModel<'stack-log-summary'>);
</script>

<div class="line-clamp-2">
    {#if showBadge}
        <StackStatusBadge status={badgeStatus} />
    {/if}

    {#if showType}
        <strong>{source.data?.Pattern ? 'Log message:' : 'Log source:'}</strong>&nbsp;
    {/if}

    <A class="inline" href={buildStackDetailsHref(source.id)}>
        {#if !source.data?.Pattern && source.data?.Source}
            <abbr title={source.data.Source}>{source.data.SourceShortName}</abbr>
        {:else}
            {source.title}
        {/if}
    </A>
    {#if source.data?.Pattern && source.data?.Source}
        <span class="text-muted-foreground">
            &middot; <abbr title={source.data.Source}>{source.data.SourceShortName}</abbr>
        </span>
    {/if}
</div>
