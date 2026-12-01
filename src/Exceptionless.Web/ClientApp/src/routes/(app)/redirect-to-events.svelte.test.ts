import { describe, expect, it, vi } from 'vitest';

import { DateFilter, EnvironmentFilter, ProjectFilter, StatusFilter, StringFilter } from '#features/events/components/filters/models.svelte.ts';

vi.mock('$app/navigation', () => ({
    goto: vi.fn()
}));

vi.mock('$app/paths', () => ({
    resolve: (path: string) => path
}));

describe('redirect-to-events', () => {
    it('preserves environment values including commas and unspecified through navigation', async () => {
        const { buildListPageHref, deserializeEnvironmentQueryParam } = await import('./redirect-to-events.svelte');
        const names = ['production', '', 'qa,east'];
        const url = new URL(buildListPageHref('events', 'organization-1', [new EnvironmentFilter(names)]), 'http://localhost');
        expect(deserializeEnvironmentQueryParam(url.searchParams.get('environment')!)).toEqual(names);
        expect(url.searchParams.has('filter')).toBe(false);
        expect(deserializeEnvironmentQueryParam('staging')).toEqual(['staging']);
        expect(deserializeEnvironmentQueryParam('"qa west"')).toEqual(['qa west']);
    });
    it('snapshots list filter query parameters from shared reactive state', async () => {
        // Arrange
        const { getListFilterQueryParams } = await import('./redirect-to-events.svelte');
        const queryParams = {
            filter: 'message:test',
            page: 2,
            project: 'project-1'
        };

        // Act
        const result = getListFilterQueryParams(queryParams);

        // Assert
        expect(result.filter).toBe('message:test');
        expect(result.project).toBe('project-1');
        expect(result.status).toBeNull();
        expect(result).not.toHaveProperty('page');
    });

    it('defines every list filter query parameter reset without unrelated state', async () => {
        // Arrange
        const { LIST_FILTER_QUERY_PARAM_RESET } = await import('./redirect-to-events.svelte');
        const queryParams = {
            bot: 'true',
            filter: 'message:test',
            first: 'false',
            level: 'error',
            limit: 20,
            project: 'project-1',
            reference: 'reference-1',
            session: 'session-1',
            stack: 'stack-1',
            status: 'open',
            tag: 'important',
            time: '1h',
            type: 'error',
            version: '1.0.0'
        };

        // Act
        Object.assign(queryParams, LIST_FILTER_QUERY_PARAM_RESET);

        // Assert
        expect(queryParams).toEqual({
            bot: null,
            environment: null,
            filter: null,
            first: null,
            level: null,
            limit: 20,
            project: null,
            reference: null,
            session: null,
            stack: null,
            status: null,
            tag: null,
            time: null,
            type: null,
            version: null
        });
    });

    it('uses an explicit all-time query value for stack event drilldowns', async () => {
        // Arrange
        const { ALL_TIME_QUERY_VALUE, buildListPageHref, getEventsNavigationOptionsForFilter } = await import('./redirect-to-events.svelte');
        const stackFilter = new StringFilter('stack', 'stack-1');
        const options = getEventsNavigationOptionsForFilter(stackFilter);

        // Act
        const href = buildListPageHref('events', 'org-1', [new DateFilter('date', '[now-7d TO now]'), stackFilter], options);
        const url = new URL(href, 'https://example.test');

        // Assert
        expect(url.pathname).toBe('/(app)/event');
        expect(url.searchParams.get('time')).toBe(ALL_TIME_QUERY_VALUE);
        expect(url.searchParams.get('stack')).toBe('stack-1');
        expect(url.searchParams.has('filters')).toBe(false);
    });

    it("searches from the start of the stack's first day for drilldowns from a details page", async () => {
        // Arrange
        const { buildListPageHref, deserializeTimeQueryParam, getDetailsNavigationOptions } = await import('./redirect-to-events.svelte');
        const firstOccurrence = new Date(2026, 8, 26, 14, 30, 15);

        // Act
        const href = buildListPageHref('events', 'org-1', [new StringFilter('error.code', '500')], getDetailsNavigationOptions(firstOccurrence));
        const url = new URL(href, 'https://example.test');

        // Assert
        expect(deserializeTimeQueryParam(url.searchParams.get('time')!)).toBe(`[${new Date(2026, 8, 26).toISOString()} TO now]`);
    });

    it('searches all time for drilldowns from a details page when the first occurrence is unknown', async () => {
        // Arrange
        const { ALL_TIME_QUERY_VALUE, buildListPageHref, getDetailsNavigationOptions } = await import('./redirect-to-events.svelte');

        // Act
        const href = buildListPageHref('events', 'org-1', [new StringFilter('error.code', '500')], getDetailsNavigationOptions());
        const url = new URL(href, 'https://example.test');

        // Assert
        expect(url.searchParams.get('time')).toBe(ALL_TIME_QUERY_VALUE);
    });

    it('uses relative duration shortcuts for time query parameters', async () => {
        // Arrange
        const { buildListPageHref, deserializeTimeQueryParam } = await import('./redirect-to-events.svelte');

        // Act
        const href = buildListPageHref('events', 'org-1', [new DateFilter('date', '[now-1h TO now]')]);
        const url = new URL(href, 'https://example.test');

        // Assert
        expect(url.searchParams.get('time')).toBe('1h');
        expect(deserializeTimeQueryParam(url.searchParams.get('time')!)).toBe('[now-1h TO now]');
    });

    it('omits date range brackets from custom time query parameters', async () => {
        // Arrange
        const { buildListPageHref, deserializeTimeQueryParam } = await import('./redirect-to-events.svelte');

        // Act
        const href = buildListPageHref('events', 'org-1', [new DateFilter('date', '[2025-01-01 TO 2025-02-01]')]);
        const url = new URL(href, 'https://example.test');

        // Assert
        expect(url.searchParams.get('time')).toBe('2025-01-01 TO 2025-02-01');
        expect(deserializeTimeQueryParam(url.searchParams.get('time')!)).toBe('[2025-01-01 TO 2025-02-01]');
    });

    it('accepts existing expanded time query parameters', async () => {
        // Arrange
        const { deserializeTimeQueryParam } = await import('./redirect-to-events.svelte');

        // Act
        const time = deserializeTimeQueryParam('now-1h TO now');

        // Assert
        expect(time).toBe('[now-1h TO now]');
    });

    it('accepts existing bracketed time query parameters', async () => {
        // Arrange
        const { deserializeTimeQueryParam } = await import('./redirect-to-events.svelte');

        // Act
        const time = deserializeTimeQueryParam('[now-1h TO now]');

        // Assert
        expect(time).toBe('[now-1h TO now]');
    });

    it('maps project filters to the project query parameter', async () => {
        // Arrange
        const { buildListPageHref } = await import('./redirect-to-events.svelte');

        // Act
        const href = buildListPageHref('events', 'org-1', [new ProjectFilter(['project-1'])]);
        const url = new URL(href, 'https://example.test');

        // Assert
        expect(url.pathname).toBe('/(app)/event');
        expect(url.searchParams.get('project')).toBe('project-1');
        expect(url.searchParams.has('filters')).toBe(false);
    });

    it('maps registered filters to explicit query parameters', async () => {
        // Arrange
        const { buildListPageHref } = await import('./redirect-to-events.svelte');

        // Act
        const href = buildListPageHref('events', 'org-1', [new StatusFilter(['open', 'regressed'] as never[])]);
        const url = new URL(href, 'https://example.test');

        // Assert
        expect(url.pathname).toBe('/(app)/event');
        expect(url.searchParams.get('status')).toBe('open,regressed');
        expect(url.searchParams.has('filter')).toBe(false);
        expect(url.searchParams.has('filters')).toBe(false);
    });

    it('falls back to raw filter expressions for unmapped filters', async () => {
        // Arrange
        const { buildListPageHref } = await import('./redirect-to-events.svelte');

        // Act
        const href = buildListPageHref('events', 'org-1', [new StringFilter('message', 'hello')]);
        const url = new URL(href, 'https://example.test');

        // Assert
        expect(url.pathname).toBe('/(app)/event');
        expect(url.searchParams.get('filter')).toBe('message:hello');
        expect(url.searchParams.has('filters')).toBe(false);
    });
});
