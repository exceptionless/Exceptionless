import { goto } from '$app/navigation';
import { resolve } from '$app/paths';
import { SvelteURLSearchParams } from 'svelte/reactivity';

import type { IFilter } from '#comp/faceted-filter/index.ts';

import { toFilter } from '#features/events/components/filters/helpers.svelte.ts';
import { toDateMathRangeSinceStartOfDay } from '#features/shared/utils/datemath.ts';

interface ListNavigationOptions {
    time?: null | string;
}

type ListPage = 'events' | 'stacks';

export const ALL_TIME_QUERY_VALUE = 'all';

const LIST_FILTER_QUERY_PARAM_NAMES = [
    'bot',
    'environment',
    'filter',
    'first',
    'level',
    'project',
    'reference',
    'session',
    'stack',
    'status',
    'tag',
    'time',
    'type',
    'version'
] as const;

export type ListFilterQueryParams = Partial<Record<ListFilterQueryParamName, null | string | undefined>>;
type ListFilterQueryParamName = (typeof LIST_FILTER_QUERY_PARAM_NAMES)[number];
type ListFilterQueryParamSnapshot = Record<ListFilterQueryParamName, null | string>;

const DATE_RANGE_PATTERN = /^\[?(?<start>.+?)\s+TO\s+(?<end>.+?)\]?$/i;
const RELATIVE_TO_NOW_PATTERN = /^now-(?<duration>\d+[Mdhmswy])$/;
const TIME_SHORTCUT_PATTERN = /^(?<duration>\d+[Mdhmswy])$/;

const listPagePaths = {
    events: '/(app)/event',
    stacks: '/(app)/stack'
} as const;

export function buildListPageHref(page: ListPage, _organizationId: string | undefined, filters: IFilter[], options: ListNavigationOptions = {}): string {
    const path = resolve(listPagePaths[page]);
    const filtersForNavigation = options.time === null ? filters.filter((filter) => filter.type !== 'date') : filters;
    const queryParams = new SvelteURLSearchParams();
    const rawFilters = filtersForNavigation.filter((filter) => filter.type !== 'date' && !trySetRegisteredFilterQueryParam(queryParams, filter));
    const rawFilter = toFilter(rawFilters);
    if (rawFilter) {
        queryParams.set('filter', rawFilter);
    }

    const dateFilter = filters.find((filter): filter is IFilter & { value: unknown } => filter.type === 'date' && 'value' in filter);
    const time = 'time' in options ? options.time : dateFilter?.value;
    if ('time' in options || typeof time === 'string') {
        queryParams.set('time', typeof time === 'string' ? serializeTimeQueryParam(time) : ALL_TIME_QUERY_VALUE);
    }

    return `${path}?${queryParams}`;
}

export const LIST_FILTER_QUERY_PARAM_RESET = Object.fromEntries(LIST_FILTER_QUERY_PARAM_NAMES.map((name) => [name, null])) as Record<
    ListFilterQueryParamName,
    null
>;

export function deserializeEnvironmentQueryParam(value: string): string[] {
    try {
        const values: unknown = JSON.parse(value);
        if (Array.isArray(values)) {
            return values.filter((name): name is string => typeof name === 'string');
        }

        if (typeof values === 'string') {
            return [values];
        }
    } catch {
        // Single names are also accepted in hand-written URLs.
    }

    return [value];
}

export function deserializeTimeQueryParam(time: string): string {
    const trimmed = time.trim();
    const shortcutMatch = TIME_SHORTCUT_PATTERN.exec(trimmed);
    if (shortcutMatch?.groups?.duration) {
        return `[now-${shortcutMatch.groups.duration} TO now]`;
    }

    if (trimmed.startsWith('[') && trimmed.endsWith(']')) {
        return trimmed;
    }

    if (trimmed.includes(' TO ')) {
        return `[${trimmed}]`;
    }

    return trimmed;
}

/**
 * Drilldowns from a stack or event details page have no time range of their own, and the event they come from can be older
 * than the list's default range. Search from the start of the day the stack first occurred, so the destination includes the
 * event the value came from and the Date filter shows the range. Without a start date, search all time.
 */
export function getDetailsNavigationOptions(since?: Date | null | string): ListNavigationOptions {
    return {
        time: toDateMathRangeSinceStartOfDay(since) ?? null
    };
}

/**
 * Stack filter drilldowns mean "show every event for this stack".
 * Clear any active date range so the destination cannot hide older stack events.
 */
export function getEventsNavigationOptionsForFilter(filter: IFilter): ListNavigationOptions | undefined {
    if (filter.type === 'string' && filter.key === 'string-stack') {
        return {
            time: null
        };
    }

    return undefined;
}

export function getListFilterQueryParams(source: ListFilterQueryParams): ListFilterQueryParamSnapshot {
    return {
        bot: source.bot ?? null,
        environment: source.environment ?? null,
        filter: source.filter ?? null,
        first: source.first ?? null,
        level: source.level ?? null,
        project: source.project ?? null,
        reference: source.reference ?? null,
        session: source.session ?? null,
        stack: source.stack ?? null,
        status: source.status ?? null,
        tag: source.tag ?? null,
        time: source.time ?? null,
        type: source.type ?? null,
        version: source.version ?? null
    };
}

export async function navigateToListPage(page: ListPage, organizationId: string | undefined, filters: IFilter[], options: ListNavigationOptions = {}) {
    await goto(buildListPageHref(page, organizationId, filters, options));
}

/**
 * Redirects to the events page with the given filter.
 * Primes the filter cache so the filter is preserved.
 */
export async function redirectToEventsWithFilter(
    organizationId: string | undefined,
    addedOrUpdated: IFilter,
    options: { time?: null | string } = {}
): Promise<void> {
    await navigateToListPage('events', organizationId, [addedOrUpdated], options);
}

export function serializeTimeQueryParam(time: string): string {
    const trimmed = time.trim();
    const rangeMatch = DATE_RANGE_PATTERN.exec(trimmed);
    const rangeStart = rangeMatch?.groups?.start?.trim();
    const rangeEnd = rangeMatch?.groups?.end?.trim();
    if (rangeStart && rangeEnd?.toLowerCase() === 'now') {
        const shortcutMatch = RELATIVE_TO_NOW_PATTERN.exec(rangeStart);
        if (shortcutMatch?.groups?.duration) {
            return shortcutMatch.groups.duration;
        }
    }

    if (rangeStart && rangeEnd) {
        return `${rangeStart} TO ${rangeEnd}`;
    }

    return trimmed;
}

function trySetRegisteredFilterQueryParam(queryParams: SvelteURLSearchParams, filter: IFilter): boolean {
    if (filter.type === 'string' && filter.key === 'string-stack' && 'value' in filter && typeof filter.value === 'string' && filter.value.trim()) {
        queryParams.set('stack', filter.value);
        return true;
    }

    if (filter.type === 'environment' && 'value' in filter && Array.isArray(filter.value) && filter.value.length > 0) {
        queryParams.set('environment', JSON.stringify(filter.value));
        return true;
    }

    if (filter.type === 'project' && 'value' in filter && Array.isArray(filter.value) && filter.value.length > 0) {
        queryParams.set('project', filter.value.join(','));
        return true;
    }

    if (
        filter.type === 'boolean' &&
        'term' in filter &&
        (filter.term === 'bot' || filter.term === 'first') &&
        'value' in filter &&
        typeof filter.value === 'boolean'
    ) {
        queryParams.set(filter.term, String(filter.value));
        return true;
    }

    if (filter.type === 'level' && 'value' in filter && Array.isArray(filter.value) && filter.value.length > 0) {
        queryParams.set('level', filter.value.join(','));
        return true;
    }

    if (filter.type === 'reference' && 'value' in filter && typeof filter.value === 'string' && filter.value.trim()) {
        queryParams.set('reference', filter.value);
        return true;
    }

    if (filter.type === 'session' && 'value' in filter && typeof filter.value === 'string' && filter.value.trim()) {
        queryParams.set('session', filter.value);
        return true;
    }

    if (filter.type === 'status' && 'value' in filter && Array.isArray(filter.value) && filter.value.length > 0) {
        queryParams.set('status', filter.value.join(','));
        return true;
    }

    if (filter.type === 'tag' && 'value' in filter && Array.isArray(filter.value) && filter.value.length > 0) {
        queryParams.set('tag', filter.value.join(','));
        return true;
    }

    if (filter.type === 'type' && 'value' in filter && Array.isArray(filter.value) && filter.value.length > 0) {
        queryParams.set('type', filter.value.join(','));
        return true;
    }

    if (
        filter.type === 'version' &&
        'term' in filter &&
        filter.term === 'version' &&
        'value' in filter &&
        typeof filter.value === 'string' &&
        filter.value.trim()
    ) {
        queryParams.set('version', filter.value);
        return true;
    }

    return false;
}
