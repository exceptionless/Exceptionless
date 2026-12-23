<script lang="ts">
    import type { Snippet } from 'svelte';

    import Circle from '@lucide/svelte/icons/circle-plus';
    import Eraser from '@lucide/svelte/icons/eraser';
    import Eye from '@lucide/svelte/icons/eye';
    import EyeOff from '@lucide/svelte/icons/eye-off';
    import { computeCommandScore } from 'bits-ui';
    import { setContext } from 'svelte';

    import type { KeywordFilter } from '#features/events/components/filters/index.ts';

    import { Badge } from '#comp/ui/badge/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Command from '#comp/ui/command/index.ts';
    import * as Popover from '#comp/ui/popover/index.ts';
    import * as Tooltip from '#comp/ui/tooltip/index.ts';

    import type { FacetedFilter, IFilter } from './models';

    import { builderContext, type FacetFilterBuilder } from './faceted-filter-builder-context.svelte';
    import FacetedFilterChip from './faceted-filter-chip.svelte';
    import { type FilterDropPosition, moveFilter } from './filter-order';
    import { type FilterScope, filterScopeKey } from './filter-scope';

    interface Props {
        changed: (filter: IFilter) => void;
        children?: Snippet;
        filters: IFilter[];
        remove: (filter?: IFilter) => void;
        /** Called with every filter, hidden ones included, in the order the user arranged the chips. */
        reorder?: (filters: IFilter[]) => void;
        time?: null | string;
    }

    let { changed, children, filters, remove, reorder, time }: Props = $props();

    setContext<FilterScope>(filterScopeKey, {
        get filters() {
            return filters;
        },
        get time() {
            return time;
        }
    });

    const CREATE_KEYWORD_FILTER_COMMAND_ITEM = 'CREATE_KEYWORD_FILTER_COMMAND_ITEM';
    let open = $state(false);
    let lastOpenFilterId = $state<string>();
    let search = $state('');
    let showHiddenFilters = $state(false);

    // Clear the builder context because multiple builders will be loaded during page navigation.
    builderContext.clear();
    let facets: FacetedFilter<IFilter>[] = $state([]);

    $effect.pre(() => {
        if (builderContext.size === 0) {
            facets = [];
            return;
        }

        const newFacets = filters
            .map((filter) => {
                const builder = builderContext.get(filter.key);
                if (!builder) {
                    return;
                }

                const f = builder.create(filter);
                // Reuse existing facet to preserve open state and avoid component recreation
                // Raw-filter drafts can contain multiple filters with the same key.
                const sameKeyFacets = facets.filter((facet) => facet.filter.key === f.key);
                const existing =
                    facets.find((facet) => facet.filter.id === f.id) ??
                    (sameKeyFacets.length === 1 && filters.filter((candidate) => candidate.key === f.key).length === 1 ? sameKeyFacets[0] : undefined);
                if (existing) {
                    if (lastOpenFilterId === existing.filter.id) {
                        lastOpenFilterId = f.id;
                    }
                    existing.filter = f;
                    existing.component = builder.component;
                    existing.title = builder.title;
                    return existing;
                }

                return {
                    component: builder.component,
                    filter: f,
                    open: lastOpenFilterId === f.id,
                    title: builder.title
                };
            })
            .filter((f): f is FacetedFilter<IFilter> => !!f);

        // Only replace the array if the set of facets actually changed
        const idsMatch = newFacets.length === facets.length && newFacets.every((f, i) => f.filter.id === facets[i]?.filter.id);
        if (!idsMatch) {
            facets = newFacets;
        }
    });

    const hiddenFilterCount = $derived(filters.filter((filter) => filter.hidden).length);
    const hiddenFilterLabel = $derived(`${hiddenFilterCount} Hidden ${hiddenFilterCount === 1 ? 'Filter' : 'Filters'}`);
    const hiddenFilterToggleLabel = $derived(
        `${showHiddenFilters ? 'Hide' : 'Show'} ${hiddenFilterCount} hidden ${hiddenFilterCount === 1 ? 'filter' : 'filters'}`
    );
    const hasFilters = $derived(filters.length > 0);
    const visibleFacets = $derived(facets.filter((facet) => !facet.filter.hidden || showHiddenFilters));

    const sortedBuilders = $derived(
        [...builderContext.entries()].sort((facetA, facetB) => {
            const priorityA = facetA[1].priority ?? 0;
            const priorityB = facetB[1].priority ?? 0;
            if (priorityA !== priorityB) {
                return priorityB - priorityA;
            }

            return facetA[1].title.localeCompare(facetB[1].title);
        })
    );

    function filterChanged(filter: IFilter) {
        changed(filter);
    }

    function filterCommand(commandValue: string, searchInput: string, commandKeywords?: string[]) {
        if (commandValue === CREATE_KEYWORD_FILTER_COMMAND_ITEM) {
            return 1; // Always visible
        }

        // For builder keys, include the builder title as keywords for better searchability
        const builder = builderContext.get(commandValue);
        const keywords = builder ? [builder.title, ...(commandKeywords ?? [])] : commandKeywords;

        return computeCommandScore(commandValue, searchInput, keywords);
    }

    function filterRemoved(filter: IFilter) {
        if (lastOpenFilterId === filter.id) {
            lastOpenFilterId = undefined;
        }

        remove(filter);
    }

    let draggedFilterId = $state<string>();
    let dropTarget = $state<{ id: string; position: FilterDropPosition }>();

    function moveChip(filterId: string, targetId: string, position: FilterDropPosition) {
        const reordered = moveFilter(filters, filterId, targetId, position);
        if (reordered !== filters) {
            reorder?.(reordered);
        }
    }

    function moveChipBy(index: number, offset: -1 | 1) {
        const facet = visibleFacets[index];
        const neighbor = visibleFacets[index + offset];
        if (facet && neighbor) {
            moveChip(facet.filter.id, neighbor.filter.id, offset < 0 ? 'before' : 'after');
        }
    }

    function onChipDragOver(event: DragEvent, filter: IFilter) {
        if (!draggedFilterId) {
            return;
        }

        event.preventDefault();
        if (event.dataTransfer) {
            event.dataTransfer.dropEffect = 'move';
        }

        if (draggedFilterId === filter.id) {
            dropTarget = undefined;
            return;
        }

        const bounds = (event.currentTarget as HTMLElement).getBoundingClientRect();
        dropTarget = {
            id: filter.id,
            position: event.clientX < bounds.left + bounds.width / 2 ? 'before' : 'after'
        };
    }

    function onChipDragStart(event: DragEvent, filter: IFilter) {
        if (!reorder) {
            return;
        }

        draggedFilterId = filter.id;
        if (event.dataTransfer) {
            event.dataTransfer.effectAllowed = 'move';
            event.dataTransfer.setData('text/plain', filter.id);
        }
    }

    function onChipDrop(event: DragEvent) {
        event.preventDefault();
        if (draggedFilterId && dropTarget) {
            moveChip(draggedFilterId, dropTarget.id, dropTarget.position);
        }

        resetDrag();
    }

    function onClose() {
        open = false;
    }

    function onCreateKeywordFromSearch() {
        const value = search.trim();
        if (!value) {
            return;
        }

        // If an existing keyword filter matches exactly, open it instead of creating a new one.
        const existingKeywordFilter = filters.find((f) => f.key === 'keyword' && (f as KeywordFilter).value === value) as KeywordFilter | undefined;

        if (existingKeywordFilter) {
            open = false;
            search = '';
            lastOpenFilterId = existingKeywordFilter.id;
            return;
        }

        const keywordBuilder = builderContext.get('keyword');
        if (keywordBuilder) {
            const filter = keywordBuilder.create() as KeywordFilter;
            filter.value = value;
            changed(filter);

            open = false;
            search = '';
            lastOpenFilterId = filter.id;
        }
    }

    function onFacetSelected(builder: FacetFilterBuilder<IFilter>) {
        facets.forEach((f) => (f.open = false));

        const filter = builder.create();
        const existingFilter = filters.find((f) => f.key === filter.key);
        if (existingFilter) {
            if (existingFilter.hidden) {
                showHiddenFilters = true;
            }

            const existingFacet = facets.find((facet) => facet.filter.id === existingFilter.id);
            if (existingFacet) {
                existingFacet.open = true;
            }

            open = false;
            lastOpenFilterId = existingFilter.id;
            return;
        }

        changed(filter);

        open = false;
        lastOpenFilterId = filter.id;
    }

    function onOpenChange(isOpen: boolean) {
        if (!isOpen) {
            onClose();
        }
    }

    function onRemoveAll() {
        lastOpenFilterId = undefined;
        remove();
    }

    function resetDrag() {
        draggedFilterId = undefined;
        dropTarget = undefined;
    }

    function toggleHiddenFilters() {
        showHiddenFilters = !showHiddenFilters;
        open = false;
    }
</script>

{#if children}
    {@render children()}
{/if}

{#each visibleFacets as facet, index (facet)}
    {@const Facet = facet.component}
    <FacetedFilterChip
        canMoveLeft={index > 0}
        canMoveRight={index < visibleFacets.length - 1}
        dimmed={facet.filter.hidden}
        dragging={draggedFilterId === facet.filter.id}
        dropPosition={dropTarget?.id === facet.filter.id ? dropTarget.position : undefined}
        moveLeft={() => moveChipBy(index, -1)}
        moveRight={() => moveChipBy(index, 1)}
        ondragend={resetDrag}
        ondragover={(event) => onChipDragOver(event, facet.filter)}
        ondragstart={(event) => onChipDragStart(event, facet.filter)}
        ondrop={onChipDrop}
        reorderable={!!reorder}
    >
        <Facet
            filter={facet.filter}
            {filterChanged}
            {filterRemoved}
            bind:open={
                () => facet.open,
                (isOpen) => {
                    lastOpenFilterId = isOpen ? facet.filter.id : undefined;
                    facet.open = isOpen;
                }
            }
            title={facet.title}
        />
    </FacetedFilterChip>
{/each}

<Popover.Root bind:open {onOpenChange}>
    <Popover.Trigger>
        {#snippet child({ props })}
            <Button
                {...props}
                class={['relative', !hasFilters && 'gap-x-1 px-3']}
                size={hasFilters ? 'icon-lg' : 'lg'}
                variant="outline"
                title={hiddenFilterCount > 0 && !showHiddenFilters ? `Manage filters (${hiddenFilterCount} hidden)` : 'Manage filters'}
                aria-label={hiddenFilterCount > 0 && !showHiddenFilters ? `Manage filters. ${hiddenFilterLabel}.` : 'Manage filters'}
            >
                <Circle class={[hasFilters ? 'size-4' : 'mr-2 size-4']} aria-hidden="true" />
                {#if hiddenFilterCount > 0 && !showHiddenFilters}
                    <Badge
                        variant="secondary"
                        class="absolute -top-1 -right-1 h-4 min-w-4 rounded-full px-1 text-[10px] leading-none shadow-sm"
                        aria-hidden="true"
                    >
                        {hiddenFilterCount}
                    </Badge>
                {/if}
                {#if !hasFilters}
                    Filter
                {/if}
            </Button>
        {/snippet}
    </Popover.Trigger>
    <Popover.Content align="start" class="w-65 p-0" side="bottom" trapFocus={false}>
        <Command.Root filter={filterCommand}>
            <Command.Input placeholder="Search..." bind:value={search} />
            <Command.List>
                <Command.Group>
                    {#each sortedBuilders as [key, builder] (key)}
                        <Command.Item value={key} onSelect={() => onFacetSelected(builder)}>
                            {builder.title}
                        </Command.Item>
                    {/each}
                </Command.Group>
                {#if search}
                    <Command.Group>
                        <Command.Item value={CREATE_KEYWORD_FILTER_COMMAND_ITEM} onSelect={onCreateKeywordFromSearch}>
                            Create Raw Filter: "{search}"
                        </Command.Item>
                    </Command.Group>
                {/if}
            </Command.List>
        </Command.Root>
        <div class="flex items-center justify-end gap-0.5 border-t px-2 py-1">
            {#if hiddenFilterCount > 0}
                <Tooltip.Root>
                    <Tooltip.Trigger>
                        {#snippet child({ props })}
                            <Button
                                {...props}
                                class="relative"
                                variant="ghost"
                                size="icon-sm"
                                onclick={toggleHiddenFilters}
                                aria-label={hiddenFilterToggleLabel}
                            >
                                {#if showHiddenFilters}
                                    <EyeOff class="text-muted-foreground size-4" />
                                {:else}
                                    <Eye class="text-muted-foreground size-4" />
                                {/if}
                                <Badge
                                    variant="secondary"
                                    class="absolute -top-1 -right-1 h-4 min-w-4 rounded-full px-1 text-[10px] leading-none shadow-sm"
                                    aria-hidden="true"
                                >
                                    {hiddenFilterCount}
                                </Badge>
                            </Button>
                        {/snippet}
                    </Tooltip.Trigger>
                    <Tooltip.Content>{hiddenFilterToggleLabel}</Tooltip.Content>
                </Tooltip.Root>
            {/if}
            {#if filters.some((f) => f.type !== 'date')}
                <Tooltip.Root>
                    <Tooltip.Trigger>
                        {#snippet child({ props })}
                            <Button {...props} variant="ghost" size="icon-sm" onclick={onRemoveAll} aria-label="Clear all filters">
                                <Eraser class="text-muted-foreground size-4" />
                            </Button>
                        {/snippet}
                    </Tooltip.Trigger>
                    <Tooltip.Content>Clear all filters</Tooltip.Content>
                </Tooltip.Root>
            {/if}
        </div>
    </Popover.Content>
</Popover.Root>
