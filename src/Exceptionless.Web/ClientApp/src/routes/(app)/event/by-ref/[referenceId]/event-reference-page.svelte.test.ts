import { render, screen } from '@testing-library/svelte';
import { expect, it, vi } from 'vitest';

import { accessToken } from '#features/auth/index.svelte.ts';

import EventReferencePage from './+page.svelte';

const mocks = vi.hoisted(() => ({ getJSON: vi.fn(), goto: vi.fn() }));
vi.mock('$app/navigation', () => ({ goto: mocks.goto }));
vi.mock('$app/paths', () => ({ resolve: (path: string, params?: { eventId: string }) => (params ? `/event/${params.eventId}` : path) }));
vi.mock('$app/state', () => ({ page: { params: { referenceId: 'parent-id' } } }));
vi.mock('#features/events/components/summary/summary.svelte', () => ({ default: () => undefined }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ getJSON: mocks.getJSON })
}));
vi.mock('@tanstack/svelte-query', async (importOriginal) => {
    const original = await importOriginal<typeof import('@tanstack/svelte-query')>();
    const queryClient = new original.QueryClient();
    return { ...original, createQuery: (options: Parameters<typeof original.createQuery>[0]) => original.createQuery(options, () => queryClient) };
});

it('lists the latest related events when no event has the reference ID', async () => {
    // Arrange
    accessToken.current = 'token';
    mocks.getJSON.mockResolvedValueOnce({ data: [], meta: {} }).mockResolvedValueOnce({ data: [{ id: 'child-event' }], meta: { total: 21 } });

    // Act
    render(EventReferencePage);

    // Assert
    await screen.findByText('No event has this reference ID. Showing the latest 1 of 21 events that name it as their parent.');
    expect(mocks.getJSON).toHaveBeenLastCalledWith('events', {
        params: expect.objectContaining({ filter: 'ref.parent:"parent-id"', include: 'total' })
    });
    // Opening the only child would send people back to the event they came from.
    expect(mocks.goto).not.toHaveBeenCalled();
    expect(screen.getByRole('link', { name: 'Open Event' }).getAttribute('href')).toBe('/event/child-event');

    const listUrl = new URL(screen.getByRole('link', { name: 'View In Events' }).getAttribute('href')!, 'http://localhost');
    expect(Object.fromEntries(listUrl.searchParams)).toMatchObject({ filter: 'ref.parent:"parent-id"', time: 'all' });
});
