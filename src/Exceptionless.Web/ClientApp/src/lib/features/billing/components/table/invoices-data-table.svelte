<script lang="ts">
    import { type StockFeatures, type Table } from '@tanstack/svelte-table';

    import type { InvoiceGridModel } from '#features/organizations/models.ts';

    import * as DataTable from '#comp/data-table/index.ts';
    import DelayedRender from '#comp/delayed-render.svelte';

    interface Props {
        isLoading: boolean;
        rowClick: (invoice: InvoiceGridModel) => void;
        table: Table<StockFeatures, InvoiceGridModel>;
    }

    let { isLoading, rowClick, table }: Props = $props();
</script>

<DataTable.Root>
    <DataTable.Body {rowClick} {table}>
        {#if isLoading}
            <DelayedRender>
                <DataTable.Loading {table} />
            </DelayedRender>
        {:else}
            <DataTable.Empty {table}>
                <strong>No invoices were found.</strong>
            </DataTable.Empty>
        {/if}
    </DataTable.Body>
    <DataTable.Footer {table}>
        <DataTable.Pagination {table} />
    </DataTable.Footer>
</DataTable.Root>
