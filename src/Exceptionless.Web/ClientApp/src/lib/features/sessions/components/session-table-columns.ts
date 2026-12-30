import { type ColumnDef, type ColumnVisibilityState, renderComponent, type StockFeatures } from '@tanstack/svelte-table';

import type { EventSummaryModel, SummaryTemplateKeys } from '#features/events/components/summary/index.ts';
import type { ColumnFormats } from '#features/saved-views/column-settings.ts';

import { getDateColumnOptions } from '#comp/data-table/date-column.ts';
import { Checkbox } from '#comp/ui/checkbox/index.ts';
import Summary from '#features/events/components/summary/summary.svelte';
import EventsUserIdentitySummaryCell from '#features/events/components/table/events-user-identity-summary-cell.svelte';
import EnvironmentName from '#features/projects/components/environment-name.svelte';

import SessionDurationCell from './session-duration-cell.svelte';

export const defaultSessionColumnVisibility: ColumnVisibilityState = { environment: false };

export function getSessionColumns(columnFormats?: ColumnFormats): ColumnDef<StockFeatures, EventSummaryModel<SummaryTemplateKeys>, unknown>[] {
    return [
        {
            cell: (props) =>
                renderComponent(Checkbox, {
                    'aria-label': 'Select row',
                    checked: props.row.getIsSelected(),
                    class: 'translate-y-[2px]',
                    disabled: !props.row.getCanSelect(),
                    indeterminate: props.row.getIsSomeSelected(),
                    onCheckedChange: (checked: 'indeterminate' | boolean) => props.row.getToggleSelectedHandler()({ target: { checked } })
                }),
            enableHiding: false,
            enableResizing: false,
            enableSorting: false,
            header: ({ table }) =>
                renderComponent(Checkbox, {
                    checked: table.getIsAllRowsSelected(),
                    indeterminate: table.getIsSomeRowsSelected() && !table.getIsAllRowsSelected(),
                    onCheckedChange: (checked: 'indeterminate' | boolean) => table.getToggleAllRowsSelectedHandler()({ target: { checked } })
                }),
            id: 'select',
            meta: {
                class: 'w-6'
            }
        },
        {
            cell: (prop) => renderComponent(Summary, { showStatus: false, showType: false, summary: prop.row.original }),
            enableSorting: false,
            header: 'Summary',
            id: 'summary',
            maxSize: 1200,
            meta: {
                class: 'w-full',
                enableWrapping: true
            },
            minSize: 240,
            size: 480
        },
        {
            cell: (prop) => renderComponent(SessionDurationCell, { summary: prop.row.original }),
            enableSorting: false,
            header: 'Duration',
            id: 'duration',
            maxSize: 320,
            meta: {
                class: 'w-40'
            },
            minSize: 96,
            size: 160
        },
        {
            cell: (prop) => renderComponent(EventsUserIdentitySummaryCell, { summary: prop.row.original }),
            enableSorting: false,
            header: 'User',
            id: 'user',
            maxSize: 480,
            meta: {
                class: 'w-56',
                enableWrapping: true
            },
            minSize: 112,
            size: 224
        },
        {
            accessorKey: 'environment',
            cell: (prop) => renderComponent(EnvironmentName, { environment: prop.getValue<string | undefined>(), projectId: prop.row.original.project_id }),
            header: 'Environment',
            id: 'environment',
            maxSize: 640,
            minSize: 96,
            size: 144
        },
        {
            ...getDateColumnOptions(columnFormats?.date),
            accessorFn: (row) => row.date,
            header: 'Date',
            id: 'date',
            maxSize: 240,
            minSize: 100
        }
    ];
}
