<script lang="ts">
    import ArrowDown from '@lucide/svelte/icons/arrow-down';
    import ArrowUp from '@lucide/svelte/icons/arrow-up';
    import ChevronsUpDown from '@lucide/svelte/icons/chevrons-up-down';

    import Number from '#comp/formatters/number.svelte';
    import SearchInput from '#comp/search-input.svelte';
    import { H3, Muted } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Table from '#comp/ui/table/index.ts';

    import type { ModuleInfo } from '../models/event-data';

    interface Props {
        modules: ModuleInfo[];
    }

    type SortColumn = 'name' | 'version';

    let { modules }: Props = $props();

    const id = $props.id();
    // Versions are not always SemVer: .NET reports four parts and browsers report script hashes.
    const collator = new Intl.Collator(undefined, {
        numeric: true
    });

    let search = $state('');
    let sortColumn = $state<SortColumn>('name');
    let sortDirection = $state<'ascending' | 'descending'>('ascending');

    const rows = $derived(
        Object.entries(Object.groupBy(modules, (module) => (typeof module.name === 'string' ? module.name : ''))).map(([name, entries = []]) => {
            const versions = [...new Set(entries.map((entry) => (typeof entry.version === 'string' ? entry.version : '')))].sort((left, right) =>
                collator.compare(right, left)
            );
            return {
                name,
                searchText: [name, ...versions].join('\n').toLowerCase(),
                version: versions[0] ?? '',
                versions
            };
        })
    );
    const sortedRows = $derived.by(() => {
        const direction = sortDirection === 'ascending' ? 1 : -1;
        return rows.toSorted((left, right) => direction * collator.compare(left[sortColumn], right[sortColumn]) || collator.compare(left.name, right.name));
    });
    const visibleRows = $derived.by(() => {
        const query = search.trim().toLowerCase();
        return sortedRows.filter((row) => row.searchText.includes(query));
    });

    // Without this, Escape closes the surrounding event sheet instead of clearing the search.
    function clearSearchOnEscape(event: KeyboardEvent) {
        if (event.key === 'Escape' && search) {
            event.stopPropagation();
            search = '';
        }
    }

    function sortBy(column: SortColumn) {
        sortDirection = sortColumn === column && sortDirection === 'ascending' ? 'descending' : 'ascending';
        sortColumn = column;
    }
</script>

{#snippet sortableHead(column: SortColumn, label: string)}
    {const direction = $derived(sortColumn === column ? sortDirection : undefined)}
    <Table.Head aria-sort={direction} class="px-0">
        <Button onclick={() => sortBy(column)} size="sm" variant="ghost">
            {label}
            {#if direction === 'ascending'}
                <ArrowUp aria-hidden="true" data-icon="inline-end" />
            {:else if direction === 'descending'}
                <ArrowDown aria-hidden="true" data-icon="inline-end" />
            {:else}
                <ChevronsUpDown aria-hidden="true" data-icon="inline-end" />
            {/if}
        </Button>
    </Table.Head>
{/snippet}

{#if modules.length}
    <div class="mt-4 mb-2 flex flex-wrap items-center justify-between gap-2">
        <H3 id={`${id}-heading`}>Modules</H3>
        <div class="flex items-center gap-2">
            <Muted class="whitespace-nowrap" role="status"><Number value={visibleRows.length} /> of <Number value={rows.length} /></Muted>
            <SearchInput
                aria-label="Search modules"
                bind:value={search}
                id={`${id}-search`}
                onkeydown={clearSearchOnEscape}
                placeholder="Search name or version"
                type="search"
            />
        </div>
    </div>
    <Table.Root aria-labelledby={`${id}-heading`} class="table-fixed">
        <Table.Header>
            <Table.Row>
                {@render sortableHead('name', 'Name')}
                {@render sortableHead('version', 'Version')}
            </Table.Row>
        </Table.Header>
        <Table.Body>
            {#each visibleRows as row (row.name)}
                <Table.Row>
                    <Table.Cell class="align-top wrap-anywhere whitespace-normal">{row.name}</Table.Cell>
                    <Table.Cell class="align-top wrap-anywhere whitespace-normal">
                        {#each row.versions as version (version)}
                            <div>{version}</div>
                        {/each}
                    </Table.Cell>
                </Table.Row>
            {:else}
                <Table.Row>
                    <Table.Cell colspan={2}>No modules match your search.</Table.Cell>
                </Table.Row>
            {/each}
        </Table.Body>
    </Table.Root>
{/if}
