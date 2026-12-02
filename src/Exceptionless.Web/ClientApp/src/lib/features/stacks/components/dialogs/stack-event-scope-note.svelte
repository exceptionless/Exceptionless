<script lang="ts">
    import TriangleAlert from '@lucide/svelte/icons/triangle-alert';

    import Number from '#comp/formatters/number.svelte';

    interface Props {
        /** The action only changes future occurrences (marking them critical), so existing events stay as they are. */
        futureOccurrencesOnly?: boolean;
        /** The action runs against every stack with events matching the filter. */
        matchingFilter: boolean;
        /** How many events are selected, when the action runs on the stacks of selected events. */
        selectedEventCount?: number;
        /** How many stacks the action changes. */
        stackCount: number;
    }

    let { futureOccurrencesOnly = false, matchingFilter, selectedEventCount = 0, stackCount }: Props = $props();
</script>

<!-- A stack action started from the events list changes whole stacks, so it reaches events the user didn't select. -->
<div class="bg-muted text-foreground flex gap-2 rounded-md px-3 py-2 text-sm" data-slot="stack-event-scope-note" role="note">
    <TriangleAlert aria-hidden="true" class="mt-0.5 size-4 shrink-0 text-amber-600 dark:text-amber-400" />
    <p>
        {#if futureOccurrencesOnly}
            {#if matchingFilter}
                This changes every stack with events matching this filter, so it applies to <strong>all future events in those stacks</strong>, including events
                outside this filter.
            {:else if stackCount === 1}
                This changes the stack of the selected {selectedEventCount === 1 ? 'event' : 'events'}, so it applies to
                <strong>all future events in that stack</strong>.
            {:else}
                This changes the <Number value={stackCount} /> stacks of the <Number value={selectedEventCount} /> selected events, so it applies to
                <strong>all future events in those stacks</strong>.
            {/if}
            {matchingFilter ? "Existing events don't change." : "Existing events, including the selected ones, don't change."}
        {:else if matchingFilter}
            This changes every stack with events matching this filter, so it applies to <strong>all events in those stacks</strong>, including events outside
            this filter.
        {:else if stackCount === 1}
            This changes the stack of the selected {selectedEventCount === 1 ? 'event' : 'events'}, so it applies to
            <strong>every event in that stack</strong>, not only the
            {#if selectedEventCount === 1}
                one
            {:else}
                <Number value={selectedEventCount} />
            {/if}
            you selected.
        {:else}
            This changes the <Number value={stackCount} /> stacks of the <Number value={selectedEventCount} /> selected events, so it applies to
            <strong>every event in those stacks</strong>, not only the ones you selected.
        {/if}
    </p>
</div>
