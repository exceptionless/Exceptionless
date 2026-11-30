<script lang="ts">
    import ArrowDown from '@lucide/svelte/icons/arrow-down';
    import ArrowUp from '@lucide/svelte/icons/arrow-up';
    import ArrowUpDown from '@lucide/svelte/icons/arrow-up-down';

    import CopyToClipboardButton from '#comp/copy-to-clipboard-button.svelte';
    import SearchInput from '#comp/search-input.svelte';
    import { H3 } from '#comp/typography/index.ts';
    import { Badge } from '#comp/ui/badge/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Popover from '#comp/ui/popover/index.ts';
    import { Switch } from '#comp/ui/switch/index.ts';
    import * as Table from '#comp/ui/table/index.ts';

    import type { ModuleInfo } from '../models/event-data';

    import { describeEventModules, type ModuleSortColumn, sortEventModules } from '../event-modules';

    let { isDotNetEvent, modules }: { isDotNetEvent?: boolean; modules: ModuleInfo[] } = $props();
    const id = $props.id();

    let search = $state('');
    let showRuntimeModules = $state(false);
    let sortColumn = $state<ModuleSortColumn>('name');
    let sortDirection = $state<'ascending' | 'descending'>('ascending');

    let query = $derived(search.trim().toLowerCase());
    let rows = $derived(describeEventModules(modules, isDotNetEvent));
    let runtimeCount = $derived(rows.filter((row) => row.isRuntime).length);
    let sortedRows = $derived(sortEventModules(rows, sortColumn, sortDirection));
    let visibleRows = $derived(
        sortedRows.filter((row) => (query ? row.nameLower.includes(query) || row.versionLower.includes(query) : showRuntimeModules || !row.isRuntime))
    );

    function sortBy(column: ModuleSortColumn) {
        if (sortColumn === column) {
            sortDirection = sortDirection === 'ascending' ? 'descending' : 'ascending';
        } else {
            sortColumn = column;
            sortDirection = column === 'name' ? 'ascending' : 'descending';
        }
    }
</script>

{#snippet sortHeader(column: ModuleSortColumn, label: string)}
    {@const active = sortColumn === column}
    {@const SortIcon = active ? (sortDirection === 'ascending' ? ArrowUp : ArrowDown) : ArrowUpDown}
    <Table.Head aria-sort={active ? sortDirection : undefined} class="w-1/2 px-0" scope="col">
        <Button onclick={() => sortBy(column)} size="sm" variant="ghost">
            {label}
            <SortIcon aria-hidden="true" data-icon="inline-end" />
        </Button>
    </Table.Head>
{/snippet}

<section aria-labelledby={`${id}-heading`} class="mt-4 flex flex-col gap-2">
    <H3 id={`${id}-heading`}>Modules</H3>
    <div class="flex flex-wrap items-center gap-x-4 gap-y-2">
        <SearchInput
            aria-label="Search modules"
            bind:value={search}
            groupClass="w-full sm:max-w-72"
            id={`${id}-search`}
            placeholder="Name, version, or build hash"
            type="search"
        />
        {#if runtimeCount && !query}
            <div class="flex min-h-8 items-center gap-2">
                <Switch bind:checked={showRuntimeModules} id={`${id}-runtime`} size="sm" />
                <label class="cursor-pointer text-sm" for={`${id}-runtime`}>Show runtime & framework modules ({runtimeCount})</label>
            </div>
        {/if}
    </div>
    <p class="text-muted-foreground text-xs tabular-nums" role="status">
        {#if query}
            {visibleRows.length} of {rows.length} {rows.length === 1 ? 'module matches' : 'modules match'}
        {:else}
            {visibleRows.length} of {rows.length} {rows.length === 1 ? 'module' : 'modules'} shown
        {/if}
    </p>

    <Table.Root aria-labelledby={`${id}-heading`} class="table-fixed">
        <Table.Header>
            <Table.Row>
                {@render sortHeader('name', 'Name')}
                {@render sortHeader('version', 'Version')}
            </Table.Row>
        </Table.Header>
        <Table.Body>
            {#each visibleRows as row (row.index)}
                <Table.Row class="only:table-row">
                    <Table.Cell class="align-top wrap-anywhere whitespace-normal">
                        {#if row.name}
                            <span class="font-medium">{row.name}</span>
                        {:else}
                            <span class="text-muted-foreground">Unnamed module</span>
                        {/if}
                        {#if row.isEntry}
                            <div class="mt-1">
                                <Badge variant="secondary">Entry module</Badge>
                            </div>
                        {/if}
                    </Table.Cell>
                    <Table.Cell class="align-top wrap-anywhere whitespace-normal">
                        {#if row.version}
                            <code class="text-xs select-all">{row.versionLabel}</code>
                            {#if row.build}
                                {@const build = row.build.slice(1)}
                                {@const shortBuild = build.length > 8 ? `${build.slice(0, 8)}…` : build}
                                <Popover.Root>
                                    <Popover.Trigger
                                        aria-label={`Show build metadata ${shortBuild} for ${row.name || 'unnamed module'}`}
                                        class="text-muted-foreground hover:text-foreground focus-visible:ring-ring inline-block min-h-6 min-w-6 rounded-sm px-1 font-mono text-xs underline decoration-dotted underline-offset-2 focus-visible:ring-2 focus-visible:outline-none"
                                        openOnHover>{shortBuild}</Popover.Trigger
                                    >
                                    <Popover.Content align="end" aria-label="Build metadata" class="w-88 max-w-[calc(100vw-2rem)]" role="dialog">
                                        <Popover.Title>Build metadata</Popover.Title>
                                        <code class="text-xs wrap-anywhere select-all">{build}</code>
                                        <div class="flex flex-wrap gap-2">
                                            <CopyToClipboardButton size="sm" title="Copy build metadata" value={build} variant="outline">
                                                Copy build metadata
                                            </CopyToClipboardButton>
                                            <CopyToClipboardButton size="sm" title="Copy full version" value={row.version} variant="outline">
                                                Copy full version
                                            </CopyToClipboardButton>
                                        </div>
                                    </Popover.Content>
                                </Popover.Root>
                            {/if}
                            {#if row.reportedVersions && row.reportedVersions.size > 1}
                                {@const otherVersions = [...row.reportedVersions].filter((version) => version !== row.versionLabel)}
                                <p class="text-muted-foreground mt-0.5 text-xs">Also reported <code>{otherVersions.join(', ')}</code></p>
                            {/if}
                        {:else}
                            <span class="text-muted-foreground">Not reported</span>
                        {/if}
                    </Table.Cell>
                </Table.Row>
            {:else}
                <Table.Row>
                    <Table.Cell class="text-muted-foreground py-4 whitespace-normal" colspan={2}>
                        {query ? 'No modules match your search.' : 'All reported modules match known runtime or framework names.'}
                    </Table.Cell>
                </Table.Row>
            {/each}
        </Table.Body>
    </Table.Root>
</section>
