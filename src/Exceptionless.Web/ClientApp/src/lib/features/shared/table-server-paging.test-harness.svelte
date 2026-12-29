<script lang="ts">
    import { createTable } from '@tanstack/svelte-table';
    import { untrack } from 'svelte';

    import { getSharedTableOptions, removeTableData, type TableCursorPagingParameters, type TableOffsetPagingParameters } from './table.svelte';

    interface Props {
        paginationStrategy: 'cursor' | 'offset';
        parameters: TableCursorPagingParameters | TableOffsetPagingParameters;
    }

    let { paginationStrategy, parameters }: Props = $props();

    const queryParameters = $state(untrack(() => ({
 ...parameters 
})));

    const table = createTable(
        getSharedTableOptions<{ id: string }>({
            columnPersistenceKey: 'table-server-paging-test',
            columns: [
                {
                    accessorKey: 'id',
                    id: 'id'
                }
            ],
            paginationStrategy: untrack(() => paginationStrategy),
            queryData: [{
 id: 'row-1' 
}, {
 id: 'row-2' 
}],
            queryParameters
        })
    );
</script>

<button onclick={() => table.setSorting([{
 desc: true, id: 'id' 
}])}>Sort descending</button>
<button onclick={() => removeTableData(table, (row) => row.id === 'row-1')}>Remove first row</button>
<output aria-label="Query parameters">{JSON.stringify(queryParameters)}</output>
<output aria-label="Visible rows">
    {table
        .getRowModel()
        .rows.map((row) => row.id)
        .join(',')}
</output>
