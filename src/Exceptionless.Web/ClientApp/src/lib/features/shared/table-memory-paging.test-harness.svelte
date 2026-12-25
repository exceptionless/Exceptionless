<script lang="ts">
    import { createTable } from '@tanstack/svelte-table';

    import DataTablePager from '#comp/data-table/data-table-pager.svelte';

    import { getSharedTableOptions, type TableMemoryPagingParameters, withClientSortedRowModel } from './table.svelte';

    interface Props {
        initialPage?: number;
        rows: { id: string; name: string }[];
    }

    let { initialPage, rows }: Props = $props();

    // svelte-ignore state_referenced_locally
    const queryParameters: TableMemoryPagingParameters = $state({
        limit: 5,
        page: initialPage
    });

    const table = createTable(
        getSharedTableOptions<{ id: string; name: string }, 'memory'>({
            columnPersistenceKey: 'table-memory-paging-test',
            columns: [
                {
                    accessorKey: 'name',
                    id: 'name'
                }
            ],
            configureOptions: (options) => ({
                ...withClientSortedRowModel(options),
                manualSorting: false
            }),
            paginationStrategy: 'memory',
            get queryData() {
                return rows;
            },
            queryParameters
        })
    );
</script>

<button
    onclick={() =>
        table.setSorting([
            {
                desc: true,
                id: 'name'
            }
        ])}
    type="button"
>
    Sort descending
</button>
<DataTablePager bind:value={queryParameters.limit!} {table} />
<output aria-label="Visible rows">
    {table
        .getRowModel()
        .rows.map((row) => row.original.name)
        .join(',')}
</output>
<output aria-label="Page parameter">{queryParameters.page ?? 'none'}</output>
