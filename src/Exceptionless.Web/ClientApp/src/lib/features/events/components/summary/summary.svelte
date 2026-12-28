<script lang="ts">
    import { StackStatus } from '#features/stacks/models.ts';

    import type { SummaryModel, SummaryTemplateKeys } from './index';

    import EventErrorSummary from './event-error-summary.svelte';
    import EventFeatureSummary from './event-feature-summary.svelte';
    import EventLogSummary from './event-log-summary.svelte';
    import EventNotFoundSummary from './event-not-found-summary.svelte';
    import EventSessionSummary from './event-session-summary.svelte';
    import EventSimpleSummary from './event-simple-summary.svelte';
    import EventSummary from './event-summary.svelte';
    import StackErrorSummary from './stack-error-summary.svelte';
    import StackFeatureSummary from './stack-feature-summary.svelte';
    import StackLogSummary from './stack-log-summary.svelte';
    import StackNotFoundSummary from './stack-not-found-summary.svelte';
    import StackSessionSummary from './stack-session-summary.svelte';
    import StackSimpleSummary from './stack-simple-summary.svelte';
    import StackSummary from './stack-summary.svelte';

    interface Props {
        linkToDetails?: boolean;
        showStatus?: boolean;
        showType?: boolean;
        summary: SummaryModel<SummaryTemplateKeys>;
    }

    let { linkToDetails = true, showStatus = true, showType = true, summary }: Props = $props();
    let showBadge: boolean = $derived(showStatus && 'status' in summary && summary.status !== 'open');
    let badgeStatus = $derived<StackStatus>(('status' in summary && (summary.status as StackStatus)) || StackStatus.Open);
    // Stack summaries always link to the stack; event summaries only when asked to.
    let isLinked = $derived(linkToDetails || summary.template_key.startsWith('stack-'));
</script>

<!-- The whole summary is the link target, so its bold type and method light up with the link on hover. -->
<div class:linked-summary={isLinked}>
    {#if summary.template_key === 'event-summary'}
        <EventSummary {linkToDetails} {showType} {summary} />
    {:else if summary.template_key === 'stack-summary'}
        <StackSummary {badgeStatus} {showBadge} {showType} {summary} />
    {:else if summary.template_key === 'event-simple-summary'}
        <EventSimpleSummary {linkToDetails} {summary} />
    {:else if summary.template_key === 'stack-simple-summary'}
        <StackSimpleSummary {badgeStatus} {showBadge} {summary} />
    {:else if summary.template_key === 'event-error-summary'}
        <EventErrorSummary {linkToDetails} {summary} />
    {:else if summary.template_key === 'stack-error-summary'}
        <StackErrorSummary {badgeStatus} {showBadge} {summary} />
    {:else if summary.template_key === 'event-session-summary'}
        <EventSessionSummary {linkToDetails} {showType} {summary} />
    {:else if summary.template_key === 'stack-session-summary'}
        <StackSessionSummary {badgeStatus} {showBadge} {showType} {summary} />
    {:else if summary.template_key === 'event-notfound-summary'}
        <EventNotFoundSummary {linkToDetails} {showType} {summary} />
    {:else if summary.template_key === 'stack-notfound-summary'}
        <StackNotFoundSummary {badgeStatus} {showBadge} {showType} {summary} />
    {:else if summary.template_key === 'event-feature-summary'}
        <EventFeatureSummary {linkToDetails} {showType} {summary} />
    {:else if summary.template_key === 'stack-feature-summary'}
        <StackFeatureSummary {badgeStatus} {showBadge} {showType} {summary} />
    {:else if summary.template_key === 'event-log-summary'}
        <EventLogSummary {linkToDetails} {showType} {summary} />
    {:else}
        <StackLogSummary {badgeStatus} {showBadge} {showType} {summary} />
    {/if}
</div>

<style>
    .linked-summary:hover :global(:is(a, strong)) {
        color: var(--primary);
    }
</style>
