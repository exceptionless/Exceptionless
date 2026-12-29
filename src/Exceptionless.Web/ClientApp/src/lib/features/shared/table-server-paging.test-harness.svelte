<script lang="ts">
    import { createTable } from '@tanstack/svelte-table';
    import { untrack } from 'svelte';

    import { getSharedTableOptions, removeTableData, type TableCursorPagingParameters, type TableOffsetPagingParameters } from './table.svelte';

    interface Props {
        paginationStrategy: 'cursor' | 'offset';
        parameters: TableCursorPagingParameters | TableOffsetPagingParameters;
    }

    let { paginationStrategy, parameters }: Props = $props();

    const queryParameters = $state(
        untrack(() => ({
            ...parameters
        }))
    );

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
            queryData: [
                {
                    id: 'row-1'
                },
                {
                    id: 'row-2'
                }
            ],
            queryMeta: {
                links: {
                    next: {
                        after: 'next-cursor',
                        rel: 'next',
                        url: '/rows?after=next-cursor'
                    },
                    previous: {
                        before: 'previous-cursor',
                        rel: 'previous',
                        url: '/rows?before=previous-cursor'
                    }
                }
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
                id: 'id'
            }
        ])}
>
    Sort descending
</button>
<button onclick={() => table.nextPage()}>Next page</button>
<button onclick={() => table.previousPage()}>Previous page</button>
<button onclick={() => table.setPageSize(10)}>Show 10 rows</button>
<button onclick={() => removeTableData(table, (row) => row.id === 'row-1')}>Remove first row</button>
<output aria-label="Query parameters">{JSON.stringify(queryParameters)}</output>
<output aria-label="Visible rows">
    {table
        .getRowModel()
        .rows.map((row) => row.id)
        .join(',')}
</output>
