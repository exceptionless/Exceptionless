<script lang="ts">
    import { createTable } from '@tanstack/svelte-table';

    import DataTablePager from '#comp/data-table/data-table-pager.svelte';

    import { getSharedTableOptions, type TableMemoryPagingParameters } from './table.svelte';

    interface Props {
        rows: { id: string }[];
    }

    let { rows }: Props = $props();

    const queryParameters: TableMemoryPagingParameters = $state({
        limit: 5
    });

    const table = createTable(
        getSharedTableOptions<{ id: string }, 'memory'>({
            columnPersistenceKey: 'table-memory-paging-test',
            columns: [
                {
                    accessorKey: 'id',
                    id: 'id'
                }
            ],
            paginationStrategy: 'memory',
            get queryData() {
                return rows;
            },
            queryParameters
        })
    );
</script>

<DataTablePager bind:value={queryParameters.limit!} {table} />
<output aria-label="Visible rows">
    {table
        .getRowModel()
        .rows.map((row) => row.id)
        .join(',')}
</output>
