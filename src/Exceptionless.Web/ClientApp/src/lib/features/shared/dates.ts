import { fromDate, getLocalTimeZone, isSameDay, isSameYear } from '@internationalized/date';

/**
 * Configuration options for date and time formatting
 */
interface DateLabelFormatOptions {
    /** Use 12-hour format with AM/PM (default: the user's locale) */
    hour12?: boolean;
    /** Show relative labels like "Today" and "Yesterday" (default: true) */
    includeRelative?: boolean;
    /** Text to join date and time parts (default: ' at ') */
    joiner?: string;
    /** Month format - 'short' for "Dec" or 'long' for "December" (default: 'long') */
    month?: 'long' | 'short';
    /** Specific timezone to format in (optional) */
    timeZone?: string;
}

/** How a date column can show its dates. The first one is the default. */
export const DATE_FORMATS = ['relative', 'auto', 'date_time', 'full'] as const;

export type DateFormat = (typeof DATE_FORMATS)[number];

/**
 * Formats a short local date and time in the browser's locale. The year is left out when it is the current one.
 */
export function formatCompactDateTime(value: Date, currentDate: Date = new Date()): string {
    return value.toLocaleString(undefined, {
        day: 'numeric',
        hour: 'numeric',
        minute: '2-digit',
        month: 'short',
        year: value.getFullYear() === currentDate.getFullYear() ? undefined : 'numeric'
    });
}

export function formatDate(value: Date): string {
    return value.toLocaleDateString(undefined, {
        day: 'numeric',
        month: 'long',
        year: 'numeric'
    });
}

/**
 * Formats a date with intelligent time display - shows minimal time components
 * and uses relative labels for recent dates.
 *
 * @param date - The date to format
 * @param currentDate - Current date for relative comparisons (default: new Date())
 * @param options - Formatting options
 * @returns Formatted date string
 *
 * @example
 * // Midnight dates show date only
 * formatDateLabel(new Date('2025-09-10T00:00:00')) // "Today"
 * formatDateLabel(new Date('2025-09-09T00:00:00')) // "Yesterday"
 * formatDateLabel(new Date('2025-08-15T00:00:00')) // "August 15"
 *
 * // Time components are shown minimally
 * formatDateLabel(new Date('2025-09-10T14:00:00')) // "Today at 2 PM"
 * formatDateLabel(new Date('2025-09-10T14:30:00')) // "Today at 2:30 PM"
 * formatDateLabel(new Date('2025-09-10T14:30:45')) // "Today at 2:30:45 PM"
 *
 * // Customizable options
 * formatDateLabel(date, now, {
 *   hour12: false,           // "Today at 14:30"
 *   month: 'short',          // "Dec 25 at 2 PM"
 *   includeRelative: false,  // "September 10 at 2 PM"
 *   joiner: ' @ ',           // "Today @ 2 PM"
 *   timeZone: 'UTC'          // Format in UTC
 * })
 */
export function formatDateLabel(date: Date, currentDate: Date = new Date(), options: DateLabelFormatOptions = {}): string {
    const { hour12, includeRelative = true, joiner = ' at ', month = 'long', timeZone } = options;

    const displayDate = fromDate(date, timeZone ?? getLocalTimeZone());
    const displayCurrentDate = fromDate(currentDate, timeZone ?? getLocalTimeZone());
    const sameDay = isSameDay(displayDate, displayCurrentDate);
    const isYesterday = isSameDay(displayDate, displayCurrentDate.subtract({ days: 1 }));
    const sameYear = isSameYear(displayDate, displayCurrentDate);

    const isMidnight = displayDate.hour === 0 && displayDate.minute === 0 && displayDate.second === 0 && displayDate.millisecond === 0;

    // Build the date formatter (omit year if same year)
    const dateFmt = new Intl.DateTimeFormat(undefined, {
        day: 'numeric',
        month,
        ...(sameYear ? undefined : { year: 'numeric' }),
        ...(timeZone ? { timeZone } : undefined)
    });

    // If exactly midnight, return date-only with relative labels
    if (isMidnight) {
        if (includeRelative && (sameDay || isYesterday)) {
            return sameDay ? 'Today' : 'Yesterday';
        }

        return dateFmt.format(date);
    }

    // Minimal time components per your rules
    const sec = displayDate.second;
    const min = displayDate.minute;

    const timeOpts: Intl.DateTimeFormatOptions = {
        hour: 'numeric',
        ...(hour12 === undefined ? {} : { hour12 }),
        ...(min > 0 || sec > 0 || !(hour12 ?? usesTwelveHourClock()) ? { minute: '2-digit' } : {}),
        ...(sec > 0 ? { second: '2-digit' } : {}),
        ...(timeZone ? { timeZone } : {})
    };

    const timeStr = new Intl.DateTimeFormat(undefined, timeOpts).format(date);

    const datePart = includeRelative && (sameDay || isYesterday) ? (sameDay ? 'Today' : 'Yesterday') : dateFmt.format(date);
    return `${datePart}${joiner}${timeStr}`;
}

/**
 * Formats a date range compactly:
 * - Same day: "May 24, 10:01 AM – 3:02 PM"
 * - Range > 1 day: omits seconds from both sides
 * - Different days: "May 24 at 10:01 AM to May 25 at 3:02 PM"
 */
export function formatDateRangeLabel(start: Date, end: Date, currentDate: Date = new Date()): string {
    const rangeMs = Math.abs(end.getTime() - start.getTime());
    const rangeExceedsDay = rangeMs > 24 * 60 * 60 * 1000;
    const sameDateStr = start.toDateString() === end.toDateString();

    // Whole days (midnight through 23:59:59): show dates only
    if (isStartOfDay(start) && isEndOfDay(end)) {
        const startDate = formatDatePart(start, currentDate);
        return sameDateStr ? startDate : `${startDate} – ${formatDatePart(end, currentDate)}`;
    }

    if (sameDateStr) {
        // Same day: show date once, both times separated by dash
        const datePart = formatDatePart(start, currentDate);
        const startTime = formatTimePart(start, rangeExceedsDay);
        const endTime = formatTimePart(end, rangeExceedsDay);
        return `${datePart}, ${startTime} – ${endTime}`;
    }

    // Different days: full label for each, but strip seconds if range > 1 day
    if (rangeExceedsDay) {
        const startCompact = formatCompactDateTimeLabel(start, currentDate);
        const endCompact = formatCompactDateTimeLabel(end, currentDate);
        return `${startCompact} to ${endCompact}`;
    }

    const startLabel = formatDateLabel(start, currentDate, { includeRelative: false, month: 'short' });
    const endLabel = formatDateLabel(end, currentDate, { includeRelative: false, month: 'short' });

    return `${startLabel} to ${endLabel}`;
}

/**
 * Formats the local date and time to the second in the browser's locale.
 */
export function formatFullDateTime(value: Date): string {
    return value.toLocaleString(undefined, {
        day: 'numeric',
        hour: 'numeric',
        minute: '2-digit',
        month: 'short',
        second: '2-digit',
        year: 'numeric'
    });
}

export function formatLongDate(value: Date): string {
    return value.toLocaleDateString(undefined, {
        day: 'numeric',
        month: 'long',
        year: 'numeric'
    });
}

/**
 * Formats the full local date and time with the time zone, for timestamp titles and screen reader text.
 */
export function formatTimestampTitle(value: Date | string): string {
    return new Date(value).toLocaleString(undefined, {
        dateStyle: 'medium',
        timeStyle: 'long'
    });
}

export function getDifferenceInSeconds(value: Date | string): number {
    return (new Date().getTime() - new Date(value).getTime()) / 1000;
}

export function getRelativeTimeFormatUnit(differenceInSeconds: number): Intl.RelativeTimeFormatUnit {
    const minute = 60;
    const hour = minute * 60;
    const day = hour * 24;
    const week = day * 7;
    const month = day * 30.44; // Average length of a month (365.24/12)
    const year = day * 365.24; // Average length of a year (accounts for leap years)

    if (differenceInSeconds < minute) {
        return 'seconds';
    } else if (differenceInSeconds < hour) {
        return 'minutes';
    } else if (differenceInSeconds < day) {
        return 'hours';
    } else if (differenceInSeconds < week) {
        return 'days';
    } else if (differenceInSeconds < month) {
        return 'weeks';
    } else if (differenceInSeconds < year) {
        return 'months';
    } else {
        return 'years';
    }
}

export function getSetIntervalTime(value: Date | string): number {
    const minute = 60;
    const hour = minute * 60;
    const day = hour * 24;

    const unit = getRelativeTimeFormatUnit(getDifferenceInSeconds(value));
    switch (unit) {
        case 'hours':
            return hour * 1000; // update every hour
        case 'minutes':
            return minute * 1000; // update every minute
        case 'seconds':
            return 15 * 1000; // update every 15 seconds
        default:
            return day * 1000; // update every day
    }
}

export function isSameUtcMonth(date: Date, other: Date = new Date()): boolean {
    return date.getUTCFullYear() === other.getUTCFullYear() && date.getUTCMonth() === other.getUTCMonth();
}

/**
 * Reads a saved date format. A missing or unknown value means the default.
 */
export function parseDateFormat(value: null | string | undefined): DateFormat {
    return DATE_FORMATS.find((format) => format === value) ?? 'relative';
}

/**
 * Whether the user's locale writes times on a 12-hour clock ("2 PM") rather than a 24-hour one ("14:00").
 * A bare hour reads well on a 12-hour clock, but a 24-hour time always needs its minutes.
 */
export function usesTwelveHourClock(locale?: string): boolean {
    const hourCycle = new Intl.DateTimeFormat(locale, { hour: 'numeric' }).resolvedOptions().hourCycle;
    return hourCycle === 'h11' || hourCycle === 'h12';
}

function formatCompactDateTimeLabel(date: Date, currentDate: Date): string {
    const datePart = formatDatePart(date, currentDate);
    const timePart = formatTimePart(date, true);
    return `${datePart} at ${timePart}`;
}

function formatDatePart(date: Date, currentDate: Date): string {
    const sameDay = date.toDateString() === currentDate.toDateString();
    const yesterday = new Date(currentDate);
    yesterday.setDate(currentDate.getDate() - 1);
    const isYesterday = date.toDateString() === yesterday.toDateString();

    if (sameDay) {
        return 'Today';
    }

    if (isYesterday) {
        return 'Yesterday';
    }

    const isSameYear = date.getFullYear() === currentDate.getFullYear();
    return new Intl.DateTimeFormat(undefined, {
        day: 'numeric',
        month: 'short',
        ...(isSameYear ? undefined : { year: 'numeric' })
    }).format(date);
}

function formatTimePart(date: Date, omitSeconds: boolean): string {
    const sec = date.getSeconds();
    const min = date.getMinutes();

    const opts: Intl.DateTimeFormatOptions = {
        hour: 'numeric',
        ...(min > 0 || (!omitSeconds && sec > 0) || !usesTwelveHourClock() ? { minute: '2-digit' } : {}),
        ...(!omitSeconds && sec > 0 ? { second: '2-digit' } : {})
    };

    return new Intl.DateTimeFormat(undefined, opts).format(date);
}

function isEndOfDay(date: Date): boolean {
    return date.getHours() === 23 && date.getMinutes() === 59 && date.getSeconds() === 59;
}

function isStartOfDay(date: Date): boolean {
    return date.getHours() === 0 && date.getMinutes() === 0 && date.getSeconds() === 0 && date.getMilliseconds() === 0;
}
