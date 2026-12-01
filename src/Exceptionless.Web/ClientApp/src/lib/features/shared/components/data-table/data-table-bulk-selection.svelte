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
    const pluralNoun = $derived(`${noun}s`);
</script>

<!--
    Lives in the table's floating toolbar next to the Actions menu, so what the actions will run against is always in view.
    While everything matching the filter is selected it says so instead of counting the page's rows.
-->
<div class="text-muted-foreground flex min-w-0 items-center gap-x-2 text-sm" data-slot="data-table-bulk-selection" role="status">
    {#if allMatchingCount !== undefined}
        <span class="text-foreground truncate font-medium">
            All <Number value={allMatchingCount} />
            <span class="sr-only sm:not-sr-only">{allMatchingCount === 1 ? noun : pluralNoun} matching this filter</span>
            selected
        </span>
        <span aria-hidden="true">·</span>
        <Button aria-label="Clear selection" class="h-auto shrink-0 p-0" onclick={onClear} variant="link">
            <span class="sm:hidden">Clear</span>
            <span class="hidden sm:inline">Clear selection</span>
        </Button>
    {:else if selectedCount > 0}
        <span class="truncate"><Number value={selectedCount} /> selected</span>
        {#if canSelectAllMatching}
            <span aria-hidden="true">·</span>
            <Button class="h-auto min-w-0 shrink gap-1 p-0" onclick={onSelectAllMatching} variant="link">
                <span class="truncate">Select all <Number value={totalMatching!} /></span>
                <span aria-hidden="true" class="hidden sm:inline">matching</span>
                <span class="sr-only">{pluralNoun} matching this filter</span>
            </Button>
        {/if}
    {/if}
</div>
