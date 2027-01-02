import { ProblemDetails } from '@foundatiofx/fetchclient';
import { error } from '@sveltejs/kit';
import { notifyManager, QueryClient, type QueryKey } from '@tanstack/svelte-query';
import { cleanup, render, screen, waitFor } from '@testing-library/svelte';
import { tick } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { accessToken } from '#features/auth/index.svelte.ts';
import { queryKeys as projectQueryKeys } from '#features/projects/api.svelte.ts';
import { queryKeys as stackQueryKeys } from '#features/stacks/api.svelte.ts';

import { queryKeys as eventQueryKeys } from '../api.svelte';
import DetailSheetHarness from './detail-sheet-refresh.test-harness.svelte';

const mocks = vi.hoisted(() => ({ getJSON: vi.fn() }));

vi.mock('$app/navigation', () => ({ beforeNavigate: vi.fn(), goto: vi.fn() }));
vi.mock('$app/state', () => ({ page: { state: {}, url: new URL('https://localhost/event') } }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ getJSON: mocks.getJSON })
}));

const event = {
    date: '2026-01-01T00:00:00Z',
    id: 'event-id',
    message: 'Example event',
    organization_id: 'organization-id',
    project_id: 'project-id',
    stack_id: 'stack-id',
    type: 'log'
};
const stack = {
    first_occurrence: '2026-01-01T00:00:00Z',
    id: 'stack-id',
    last_occurrence: '2026-01-01T00:00:00Z',
    organization_id: 'organization-id',
    project_id: 'project-id',
    references: [],
    status: 'open',
    tags: [],
    title: 'Example stack',
    total_occurrences: 1,
    type: 'log'
};
const grouping = { duplicates: [], explanation: 'Log messages.', merged_stacks: [] };
const project = { id: 'project-id', name: 'Example project', organization_id: 'organization-id' };

const cases = [
    { content: 'Example event', events: [event], path: 'events/event-id', queryKey: eventQueryKeys.id('event-id'), sheet: 'event' as const },
    { content: 'Example event', events: [event], path: 'projects/project-id', queryKey: projectQueryKeys.id('project-id'), sheet: 'event' as const },
    { content: 'Example event', events: [event], path: 'events/event-id', queryKey: eventQueryKeys.id('event-id'), sheet: 'stack' as const },
    // A stack without events, such as a discarded one, shows only its stack card.
    { content: 'Example stack', events: [], path: 'stacks/stack-id', queryKey: stackQueryKeys.id('stack-id'), sheet: 'stack' as const },
    { content: 'Example stack', events: [], path: 'stacks/stack-id/events', queryKey: eventQueryKeys.stacks('stack-id'), sheet: 'stack' as const }
];

function createProblem(status: number): ProblemDetails {
    const problem = new ProblemDetails();
    problem.status = status;
    return problem;
}

function respond(events: unknown[], failingPath?: string, fail?: () => never): void {
    const responses: Record<string, unknown> = {
        'events/event-id': event,
        'projects/project-id': project,
        'stacks/stack-id': stack,
        'stacks/stack-id/events': events,
        'stacks/stack-id/grouping': grouping
    };
    mocks.getJSON.mockImplementation(async (path: string) => (path === failingPath ? fail?.() : { data: responses[path] ?? {} }));
}

// The response middleware raises a missing or inaccessible resource as a SvelteKit error.
const notFound = () => error(404, 'Not found');
const unavailable = () => {
    throw createProblem(503);
};
const upgradeRequired = () => {
    throw createProblem(426);
};

// Applies the refresh result to the sheet, so a test can assert that nothing happened.
notifyManager.setScheduler((callback) => callback());

describe('event and stack detail sheets when a request fails', () => {
    let client: QueryClient;
    const onError = vi.fn();

    async function openSheet({ content, events, sheet }: Pick<(typeof cases)[number], 'content' | 'events' | 'sheet'>): Promise<HTMLElement> {
        respond(events);
        render(DetailSheetHarness, { client, onError, sheet });
        const element = await screen.findByText(content);
        await vi.waitUntil(() => client.isFetching() === 0);
        return element;
    }

    async function refresh(queryKey: QueryKey): Promise<void> {
        await client.invalidateQueries({ queryKey });
        await tick();
    }

    beforeEach(() => {
        accessToken.current = 'test-token';
        client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
    });

    afterEach(() => {
        cleanup();
        client.clear();
        accessToken.current = null;
    });

    it.each(cases)('keeps the $sheet sheet open when refreshing $path fails', async ({ content, events, path, queryKey, sheet }) => {
        // Arrange
        const element = await openSheet({ content, events, sheet });
        respond(events, path, unavailable);

        // Act
        await refresh(queryKey);

        // Assert
        expect(client.getQueryCache().findAll({ predicate: (query) => query.state.status === 'error', queryKey })).toHaveLength(1);
        expect(onError).not.toHaveBeenCalled();
        expect(element.isConnected).toBe(true);
    });

    it.each(cases)('reports a 404 to the page when refreshing $path in the $sheet sheet', async ({ content, events, path, queryKey, sheet }) => {
        // Arrange
        await openSheet({ content, events, sheet });
        respond(events, path, notFound);

        // Act
        await refresh(queryKey);

        // Assert
        expect(onError).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ status: 404 }));
    });

    it('reports an upgrade prompt to the page when a refresh needs one', async () => {
        // Arrange
        await openSheet({ content: 'Example event', events: [event], sheet: 'event' });
        respond([event], 'events/event-id', upgradeRequired);

        // Act
        await refresh(eventQueryKeys.id('event-id'));

        // Assert
        expect(onError).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ status: 426 }));
    });

    it.each(cases)('reports a failed first load of $path in the $sheet sheet to the page', async ({ events, path, sheet }) => {
        // Arrange
        respond(events, path, unavailable);

        // Act
        render(DetailSheetHarness, { client, onError, sheet });

        // Assert
        await waitFor(() => expect(onError).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ status: 503 })));
    });
});
