import { renderComponent } from '@tanstack/svelte-table';

import FormattedDate from '#comp/formatters/formatted-date.svelte';
import { type DateFormat, parseDateFormat } from '#shared/dates.ts';

const DATE_COLUMN_SIZES: Record<DateFormat, number> = {
    auto: 184,
    date_time: 184,
    full: 208,
    relative: 144
};

/** The column definition fields that depend on the date format chosen for the column. A width the user sets still wins. */
export function getDateColumnOptions(columnFormat: string | undefined) {
    const format = parseDateFormat(columnFormat);
    return {
        cell: (prop: { getValue: () => unknown }) => renderComponent(FormattedDate, { format, value: prop.getValue() as string }),
        meta: {
            enableDateFormat: true
        },
        size: DATE_COLUMN_SIZES[format]
    };
}
