<script lang="ts">
    import { createTable } from '@tanstack/svelte-table';
    import { untrack } from 'svelte';

    import DataTablePager from '#comp/data-table/data-table-pager.svelte';

    import { getSharedTableOptions, type TableMemoryPagingParameters, withClientSortedRowModel } from './table.svelte';

    interface Props {
        clientSorting?: boolean;
        page?: number;
        rows: { id: string }[];
    }

    let { clientSorting = true, page, rows }: Props = $props();

    const queryParameters: TableMemoryPagingParameters = $state({
        limit: 5,
        page: untrack(() => page)
    });

    const table = createTable(
        getSharedTableOptions<{ id: string }, 'memory'>({
            columnPersistenceKey: 'table-memory-paging-test',
            columns: [
                {
                    accessorFn: (row) => Number(row.id),
                    id: 'id'
                }
            ],
            configureOptions: (options) =>
                untrack(() => clientSorting)
                    ? {
                          ...withClientSortedRowModel(options),
                          manualSorting: false
                      }
                    : options,
            paginationStrategy: 'memory',
            get queryData() {
                return rows;
            },
            queryParameters
        })
    );
</script>

<button onclick={() => table.getColumn('id')?.toggleSorting(true)}>Sort descending</button>
<button onclick={() => table.setPageSize(10)}>Show 10 rows</button>
<DataTablePager bind:value={queryParameters.limit!} {table} />
<output aria-label="Visible rows">
    {table
        .getRowModel()
        .rows.map((row) => row.id)
        .join(',')}
</output>
