<script lang="ts">
    import Number from '#comp/formatters/number.svelte';
    import { Button } from '#comp/ui/button/index.ts';

    interface Props {
        /** Set while every item matching the filter is selected. The actions then run against the filter, not the rows. */
        allMatchingCount?: number;
        /** True when every row of the current page is selected. */
        isPageSelected: boolean;
        /** What the rows are, in the singular, e.g. "event" or "stack". */
        noun: string;
        onClear: () => void;
        onSelectAllMatching: () => void;
        /** How many rows the current page shows. */
        pageCount: number;
        /** How many rows of the current page are selected. */
        selectedCount: number;
        /** How many items match the filter, once known. The offer only appears when more items match than the page shows. */
        totalMatching?: number;
    }

    let { allMatchingCount, isPageSelected, noun, onClear, onSelectAllMatching, pageCount, selectedCount, totalMatching }: Props = $props();

    const canSelectAllMatching = $derived(allMatchingCount === undefined && isPageSelected && totalMatching !== undefined && totalMatching > pageCount);
    const hasSelection = $derived(allMatchingCount !== undefined || selectedCount > 0);
    const pluralNoun = $derived(`${noun}s`);
</script>

<!--
    Lives in the table's floating toolbar next to the Actions menu, so what the actions will run against is always in view.
    While everything matching the filter is selected it says so instead of counting the page's rows. Counts of everything
    matching are approximate (~), because matches can come and go before the action runs.
    On narrow screens the page hides the pager while anything is selected, and this shows short text and a Clear segment.
-->
<div class="text-muted-foreground flex min-w-0 flex-1 items-center gap-x-2 text-sm" data-slot="data-table-bulk-selection" role="status">
    {#if allMatchingCount !== undefined}
        <span class="text-foreground truncate font-medium">
            <span class="sr-only sm:not-sr-only">All</span>
            ~<Number value={allMatchingCount} />
            <span class="sr-only sm:not-sr-only">{allMatchingCount === 1 ? noun : pluralNoun} matching this filter</span>
            selected
        </span>
        <span aria-hidden="true" class="hidden sm:inline">·</span>
        <Button class="hidden h-auto shrink-0 p-0 sm:inline-flex" onclick={onClear} variant="link">Clear selection</Button>
    {:else if selectedCount > 0}
        <span class="shrink-0"><Number value={selectedCount} /> selected</span>
        {#if canSelectAllMatching}
            <span aria-hidden="true">·</span>
            <Button class="h-auto min-w-0 shrink p-0" onclick={onSelectAllMatching} variant="link">
                <span aria-hidden="true" class="truncate sm:hidden">All ~<Number value={totalMatching!} /></span>
                <span aria-hidden="true" class="hidden truncate sm:inline">Select all ~<Number value={totalMatching!} /> matching</span>
                <span class="sr-only">Select all ~<Number value={totalMatching!} /> {pluralNoun} matching this filter</span>
            </Button>
        {/if}
    {/if}
    {#if hasSelection}
        <!-- Takes the pager's place at the right edge of the toolbar on narrow screens, styled like the toolbar's other segments. -->
        <Button class="ml-auto shrink-0 rounded-l-none rounded-r-lg border-0 border-l sm:hidden" onclick={onClear} title="Clear selection" variant="outline">
            <span class="sr-only">Clear selection</span>
            <span aria-hidden="true">Clear</span>
        </Button>
    {/if}
</div>
