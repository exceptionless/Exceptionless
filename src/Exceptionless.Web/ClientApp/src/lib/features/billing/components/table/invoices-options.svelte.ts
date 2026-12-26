import type { FetchClientResponse, ProblemDetails } from '@foundatiofx/fetchclient';
import type { CreateQueryResult } from '@tanstack/svelte-query';

import { type ColumnDef, renderComponent, type StockFeatures } from '@tanstack/svelte-table';

import type { InvoiceGridModel } from '#features/organizations/models.ts';

import Currency from '#comp/formatters/currency.svelte';
import DateTime from '#comp/formatters/date-time.svelte';
import { getInvoiceStatusLabel } from '#features/billing/invoice.ts';
import { getSharedTableOptions, type TableCursorPagingParameters } from '#features/shared/table.svelte.ts';

import InvoiceActionsCell from './invoice-actions-cell.svelte';

export function getColumns(onOpen: (invoice: InvoiceGridModel) => void): ColumnDef<StockFeatures, InvoiceGridModel, unknown>[] {
    return [
        {
            accessorKey: 'id',
            cell: (info) => info.getValue(),
            enableSorting: false,
            header: 'Payment Number'
        },
        {
            accessorKey: 'date',
            cell: (info) =>
                renderComponent(DateTime, {
                    value: info.getValue<string>()
                }),
            enableSorting: false,
            header: 'Date'
        },
        {
            accessorKey: 'total',
            cell: (info) =>
                renderComponent(Currency, {
                    value: info.getValue<number>()
                }),
            enableSorting: false,
            header: 'Amount'
        },
        {
            accessorKey: 'status',
            cell: (info) => getInvoiceStatusLabel(info.row.original.status, info.row.original.total),
            enableSorting: false,
            header: 'Status'
        },
        {
            cell: (info) =>
                renderComponent(InvoiceActionsCell, {
                    invoice: info.row.original,
                    onOpen
                }),
            enableSorting: false,
            header: 'Actions',
            id: 'actions',
            meta: {
                class: 'w-25'
            }
        }
    ];
}

export function getTableOptions(
    queryParameters: TableCursorPagingParameters,
    queryResponse: CreateQueryResult<FetchClientResponse<InvoiceGridModel[]>, ProblemDetails>,
    onOpen: (invoice: InvoiceGridModel) => void
) {
    return getSharedTableOptions<InvoiceGridModel>({
        columnPersistenceKey: 'invoices',
        columns: getColumns(onOpen),
        paginationStrategy: 'cursor',
        get queryData() {
            return queryResponse.data?.data ?? [];
        },
        get queryMeta() {
            return queryResponse.data?.meta;
        },
        queryParameters
    });
}
