<script lang="ts">
    import { type ColumnSizingState, createTable, renderComponent } from '@tanstack/svelte-table';

    import type { EventSummaryModel, StackSummaryModel, SummaryModel, SummaryTemplateKeys } from '#features/events/components/summary/index.ts';

    import { buildEventDetailsHref, buildStackDetailsHref } from '#features/events/components/summary/index.ts';
    import Summary from '#features/events/components/summary/summary.svelte';
    import { getSharedTableOptions } from '#features/shared/table.svelte.ts';
    import { StackStatus } from '#features/stacks/models.ts';

    import DataTableBody from './data-table-body.svelte';
    import DataTableEmpty from './data-table-empty.svelte';

    interface Props {
        allColumnsSized?: boolean;
        autoFillColumnId?: null | string;
        empty?: boolean;
        fullWidthSummary?: boolean;
        kind: 'event' | 'stack';
        onAutoFillColumnResized?: (columnId: string) => void;
        onRowClick: (row: TestSummary) => void;
        sizedFullWidthSummary?: boolean;
        wrappedColumnIds?: readonly string[];
    }

    type TestSummary = EventSummaryModel<'event-error-summary'> | StackSummaryModel<'stack-error-summary'>;

    let {
        allColumnsSized = false,
        autoFillColumnId,
        empty = false,
        fullWidthSummary = false,
        kind,
        onAutoFillColumnResized,
        onRowClick,
        sizedFullWidthSummary = false,
        wrappedColumnIds = []
    }: Props = $props();

    const summaryData = {
        Message: 'Unexpected end of Stream, the content may have already been read by another component.',
        Method: 'MoveNext',
        Type: 'IOException'
    };
    const eventSummary: EventSummaryModel<'event-error-summary'> = {
        data: summaryData,
        date: '2026-07-28T00:00:00Z',
        id: 'event-id',
        project_id: 'project-id',
        stack_id: 'stack-id',
        tags: [],
        template_key: 'event-error-summary'
    };
    const stackSummary: StackSummaryModel<'stack-error-summary'> = {
        data: summaryData,
        first_occurrence: '2026-07-28T00:00:00Z',
        id: 'stack-id',
        last_occurrence: '2026-07-28T00:00:00Z',
        project_id: 'project-id',
        status: StackStatus.Open,
        tags: [],
        template_key: 'stack-error-summary',
        title: 'Unexpected end of Stream, the content may have already been read by another component.',
        total: 1,
        total_users: 1,
        users: 1
    };
    const summary: TestSummary = $derived(kind === 'event' ? eventSummary : stackSummary);
    const queryParameters = {
        limit: 20,
        page: 1
    };

    function getDefaultColumnSizing(): ColumnSizingState | undefined {
        if (allColumnsSized) {
            return {
                date: 130,
                summary: 140
            };
        }

        return sizedFullWidthSummary
            ? {
                  summary: 180
              }
            : undefined;
    }

    const table = createTable(
        getSharedTableOptions<TestSummary, 'memory'>({
            columnPersistenceKey: 'row-navigation-test',
            columns: [
                {
                    cell: 'Select row',
                    enableResizing: false,
                    header: 'Select',
                    id: 'select'
                },
                {
                    cell: (props) =>
                        renderComponent(Summary, {
                            showStatus: false,
                            summary: props.row.original
                        }),
                    header: 'Summary',
                    id: 'summary',
                    meta: {
                        get class() {
                            return fullWidthSummary ? 'w-full' : 'w-60 min-w-60 max-w-60';
                        },
                        enableWrapping: true
                    },
                    minSize: 120,
                    size: 160
                },
                {
                    cell: (props) => props.row.original.id,
                    header: 'Date',
                    id: 'date'
                }
            ],
            get defaultColumnSizing() {
                return getDefaultColumnSizing();
            },
            enableColumnResizing: true,
            paginationStrategy: 'memory',
            get queryData() {
                return empty ? [] : [summary];
            },
            queryParameters
        })
    );
</script>

<DataTableBody
    {autoFillColumnId}
    {onAutoFillColumnResized}
    rowClick={onRowClick}
    {wrappedColumnIds}
    rowHref={(row: SummaryModel<SummaryTemplateKeys>) => (kind === 'event' ? buildEventDetailsHref(row.id) : buildStackDetailsHref(row.id))}
    {table}
>
    {#if empty}
        <DataTableEmpty {table} />
    {/if}
</DataTableBody>
