<script lang="ts">
    import * as Tooltip from '#comp/ui/tooltip/index.ts';
    import DateFacetedFilterBuilder from '#features/events/components/filters/date-faceted-filter-builder.svelte';
    import KeywordFacetedFilterBuilder from '#features/events/components/filters/keyword-faceted-filter-builder.svelte';

    import type { IFilter } from './models';

    import FacetedFilterBuilder from './faceted-filter-builder.svelte';

    let {
        changed,
        filters,
        remove,
        reorder
    }: { changed: (filter: IFilter) => void; filters: IFilter[]; remove: (filter?: IFilter) => void; reorder?: (filters: IFilter[]) => void } = $props();
</script>

<Tooltip.Provider>
    <FacetedFilterBuilder {filters} {changed} {remove} {reorder}>
        <DateFacetedFilterBuilder term="date" title="Date" />
        <KeywordFacetedFilterBuilder />
    </FacetedFilterBuilder>
</Tooltip.Provider>
