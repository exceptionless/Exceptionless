import { FetchClient } from '@foundatiofx/fetchclient';
import { QueryClient } from '@tanstack/svelte-query';
import { render, screen, waitFor } from '@testing-library/svelte';
import { beforeEach, describe, expect, it, type Mock, vi } from 'vitest';

import { accessToken } from '#features/auth/index.svelte.ts';

import EventReferencePage from './+page.svelte';

const mocks = vi.hoisted(() => ({
    goto: vi.fn(),
    page: { params: { referenceId: '' } },
    queryClient: undefined as QueryClient | undefined,
    useFetchClient: vi.fn()
}));

vi.mock('$app/navigation', () => ({ goto: mocks.goto }));
vi.mock('$app/paths', () => ({ resolve: (path: string, params?: { eventId: string }) => (params ? `/event/${params.eventId}` : '/event') }));
vi.mock('$app/state', () => ({ page: mocks.page }));
vi.mock('#features/events/components/summary/summary.svelte', () => ({ default: () => undefined }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: mocks.useFetchClient
}));

vi.mock('@tanstack/svelte-query', async (importOriginal) => {
    const original = await importOriginal<typeof import('@tanstack/svelte-query')>();
    return {
        ...original,
        createQuery: (options: Parameters<typeof original.createQuery>[0]) => original.createQuery(options, () => mocks.queryClient!)
    };
});

const referenceId = '63cb4802-3e26-48ee-b4b6-3b1a386e83e3';
const directPath = `/api/v2/events/by-ref/${referenceId}`;

describe('Event reference page', () => {
    let fetch: Mock<typeof globalThis.fetch>;

    beforeEach(() => {
        vi.clearAllMocks();
        accessToken.current = 'token';
        mocks.page.params.referenceId = referenceId;
        mocks.queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
        fetch = vi.fn<typeof globalThis.fetch>();
        const client = new FetchClient({ baseUrl: 'http://localhost/api/v2/', fetch });
        // The app layout reads the total from this header.
        client.use(async (context, next) => {
            await next();
            const total = context.response?.headers.get('X-Result-Count');
            if (context.response && total) {
                context.response.meta.total = parseInt(total);
            }
        });
        mocks.useFetchClient.mockReturnValue(client);
    });

    function respondWith(directEventIds: string[], childEventIds: string[], totalChildren = childEventIds.length) {
        fetch.mockImplementation(async (input) => {
            const url = new URL((input as Request).url);
            const ids = url.pathname === directPath ? directEventIds : childEventIds;
            const headers = url.searchParams.get('include') === 'total' ? { 'X-Result-Count': `${totalChildren}` } : undefined;
            return Response.json(
                ids.map((id) => ({ id })),
                { headers }
            );
        });
    }

    function requestedUrls() {
        return fetch.mock.calls.map(([input]) => new URL((input as Request).url));
    }

    it('opens the event with the reference ID without looking for its children', async () => {
        // Arrange
        respondWith(['parent-event'], ['child-event']);

        // Act
        render(EventReferencePage);

        // Assert
        await waitFor(() => expect(mocks.goto).toHaveBeenCalledWith('/event/parent-event', { replace: true }));
        expect(requestedUrls().map((url) => url.pathname)).toEqual([directPath]);
    });

    it('lists a single child instead of opening it when no event has the reference ID', async () => {
        // Arrange
        respondWith([], ['child-event']);

        // Act
        render(EventReferencePage);

        // Assert
        await screen.findByText('No event has this reference ID. Showing events that name it as their parent.');
        expect(screen.getByRole('link', { name: 'Open Event' }).getAttribute('href')).toBe('/event/child-event');
        expect(mocks.goto).not.toHaveBeenCalled();

        const childUrl = requestedUrls()[1]!;
        expect(childUrl.pathname).toBe('/api/v2/events');
        expect(childUrl.searchParams.get('filter')).toBe(`ref.parent:"${referenceId}"`);

        const listUrl = new URL(screen.getByRole('link', { name: 'View In Events' }).getAttribute('href')!, 'http://localhost');
        expect(listUrl.searchParams.get('filter')).toBe(`ref.parent:"${referenceId}"`);
        expect(listUrl.searchParams.get('time')).toBe('all');
    });

    it('says how many children there are when only the latest are listed', async () => {
        // Arrange
        const childEventIds = Array.from({ length: 20 }, (_, index) => `child-event-${index}`);
        respondWith([], childEventIds, 21);

        // Act
        render(EventReferencePage);

        // Assert
        await screen.findByText('No event has this reference ID. Showing the latest 20 of 21 events that name it as their parent.');
        expect(screen.getAllByRole('link', { name: 'Open Event' })).toHaveLength(20);
        expect(requestedUrls()[1]!.searchParams.get('include')).toBe('total');
    });

    it('says nothing was found when neither lookup matches', async () => {
        // Arrange
        respondWith([], []);

        // Act
        render(EventReferencePage);

        // Assert
        await screen.findByText('No events were found for this reference.');
        expect(mocks.goto).not.toHaveBeenCalled();
    });

    it('never searches with an ID that the reference lookup rejects', async () => {
        // Arrange
        mocks.page.params.referenceId = 'x" OR type:error OR "';
        fetch.mockImplementation(
            async () =>
                new Response(JSON.stringify({ status: 404, title: 'Not Found' }), { headers: { 'Content-Type': 'application/problem+json' }, status: 404 })
        );

        // Act
        render(EventReferencePage);

        // Assert
        await screen.findByText('Unable to load events for this reference.');
        expect(requestedUrls().map((url) => url.pathname)).toEqual([`/api/v2/events/by-ref/${encodeURIComponent('x" OR type:error OR "')}`]);
    });
});
