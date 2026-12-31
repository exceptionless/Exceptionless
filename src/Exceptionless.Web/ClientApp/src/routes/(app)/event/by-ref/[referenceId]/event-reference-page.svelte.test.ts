import { render, screen } from '@testing-library/svelte';
import { beforeEach, expect, it, vi } from 'vitest';

import { accessToken } from '#features/auth/index.svelte.ts';

import EventReferencePage from './+page.svelte';

const mocks = vi.hoisted(() => ({ getJSON: vi.fn(), goto: vi.fn(), offset: undefined as string | undefined }));
vi.mock('$app/navigation', () => ({ goto: mocks.goto }));
vi.mock('$app/paths', () => ({ resolve: (path: string, params?: { eventId: string }) => (params ? `/event/${params.eventId}` : path) }));
vi.mock('$app/state', () => ({ page: { params: { referenceId: 'reference-id' } } }));
vi.mock('#features/events/components/summary/summary.svelte', () => ({ default: () => undefined }));
vi.mock('#shared/api/api.svelte.ts', async (importOriginal) => ({
    ...(await importOriginal<typeof import('#shared/api/api.svelte.ts')>()),
    get DEFAULT_OFFSET() {
        return mocks.offset;
    }
}));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ getJSON: mocks.getJSON })
}));
vi.mock('@tanstack/svelte-query', async (importOriginal) => {
    const original = await importOriginal<typeof import('@tanstack/svelte-query')>();
    return {
        ...original,
        createQuery: (options: Parameters<typeof original.createQuery>[0]) => {
            const queryClient = new original.QueryClient({ defaultOptions: { queries: { retry: false } } });
            return original.createQuery(options, () => queryClient);
        }
    };
});

beforeEach(() => {
    accessToken.current = 'token';
    mocks.offset = undefined;
});

it('shows a loading message until the events arrive', () => {
    // Arrange
    mocks.getJSON.mockReturnValue(new Promise(() => {}));

    // Act
    render(EventReferencePage);

    // Assert
    expect(screen.getByText('Loading events...')).toBeTruthy();
});

it('opens the event when only one has the reference ID', async () => {
    // Arrange
    mocks.getJSON.mockResolvedValue({ data: [{ id: 'only-event' }], meta: {} });

    // Act
    render(EventReferencePage);

    // Assert
    await vi.waitFor(() => expect(mocks.goto).toHaveBeenCalledExactlyOnceWith('/event/only-event', { replace: true }));
    expect(mocks.getJSON).toHaveBeenCalledExactlyOnceWith('events/by-ref/reference-id', {
        params: { limit: 20, mode: 'summary' }
    });
});

it('sends the time zone offset when the browser is not on UTC', async () => {
    // Arrange
    mocks.offset = '-360m';
    mocks.getJSON.mockResolvedValue({ data: [], meta: {} });

    // Act
    render(EventReferencePage);

    // Assert
    await vi.waitFor(() => expect(mocks.getJSON).toHaveBeenCalledWith('events/by-ref/reference-id', { params: expect.objectContaining({ offset: '-360m' }) }));
});

it('lists the events when several have the reference ID', async () => {
    // Arrange
    mocks.getJSON.mockResolvedValue({ data: [{ id: 'first-event' }, { id: 'second-event' }], meta: {} });

    // Act
    render(EventReferencePage);

    // Assert
    await screen.findByText('Found 2 events for this reference.');
    expect(screen.getAllByRole('link', { name: 'Open Event' }).map((link) => link.getAttribute('href'))).toEqual(['/event/first-event', '/event/second-event']);
    expect(getLinkQuery('View In Events')).toEqual({ filter: 'reference:"reference-id"', limit: '20', time: 'all' });
    expect(mocks.goto).not.toHaveBeenCalled();
});

it('offers an event search when nothing has the reference ID', async () => {
    // Arrange
    mocks.getJSON.mockResolvedValue({ data: [], meta: {} });

    // Act
    render(EventReferencePage);

    // Assert
    await screen.findByText('No events were found for this reference.');
    expect(getLinkQuery('Search Events')).toEqual({ filter: 'reference:"reference-id"', limit: '20', time: 'all' });
    expect(mocks.goto).not.toHaveBeenCalled();
});

it('shows an error when the events cannot be loaded', async () => {
    // Arrange
    mocks.getJSON.mockRejectedValue(new Error('unavailable'));

    // Act
    render(EventReferencePage);

    // Assert
    await screen.findByText('Unable to load events for this reference.');
});

it.each([
    { shown: 'events', total: 1 },
    { shown: 'the latest 1 of 21 events', total: 21 }
])('lists $shown that name the ID as their parent when no event has it', async ({ shown, total }) => {
    // Arrange
    mocks.getJSON.mockResolvedValueOnce({ data: [], meta: {} }).mockResolvedValueOnce({ data: [{ id: 'child-event' }], meta: { total } });

    // Act
    render(EventReferencePage);

    // Assert
    await screen.findByText(`No event has this reference ID. Showing ${shown} that name it as their parent.`);
    expect(mocks.getJSON).toHaveBeenLastCalledWith('events', {
        params: { filter: 'ref.parent:"reference-id"', include: 'total', limit: 20, mode: 'summary' }
    });
    // Opening the only child would send people back to the event they came from.
    expect(mocks.goto).not.toHaveBeenCalled();
    expect(screen.getByRole('link', { name: 'Open Event' }).getAttribute('href')).toBe('/event/child-event');
    expect(getLinkQuery('View In Events')).toEqual({ filter: 'ref.parent:"reference-id"', limit: '20', time: 'all' });
});

function getLinkQuery(name: string) {
    const { searchParams } = new URL(screen.getByRole<HTMLAnchorElement>('link', { name }).href);
    return Object.fromEntries(searchParams);
}
