import { QueryClient } from '@tanstack/svelte-query';
import { fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { accessToken } from '#features/auth/index.svelte.ts';

import DetailSheetHarness from './detail-sheet-refresh.test-harness.svelte';
import { shouldResetActiveEventTab } from './events-overview-tab-state';

const mocks = vi.hoisted(() => ({ getJSON: vi.fn() }));

vi.mock('$app/navigation', () => ({ beforeNavigate: vi.fn(), goto: vi.fn() }));
vi.mock('$app/state', () => ({ page: { state: {}, url: new URL('https://localhost/event') } }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ getJSON: mocks.getJSON })
}));

describe('event overview tab state', () => {
    it('waits for project metadata before deciding whether a promoted tab is unavailable', () => {
        const activeTab = 'Customer Context';

        expect(shouldResetActiveEventTab(true, true, ['Overview', 'Exception'], activeTab)).toBe(false);
        expect(shouldResetActiveEventTab(true, false, ['Overview', 'Exception', activeTab], activeTab)).toBe(false);
        expect(shouldResetActiveEventTab(true, false, ['Overview', 'Exception'], activeTab)).toBe(true);
    });
});

describe('event overview in the event sheet', () => {
    // Ordered from the oldest event to the newest.
    const modules = [{ name: 'Example.App' }, { name: 'Example.Tools' }];
    const stackEvents = [
        { error: { modules, type: 'OlderException' }, id: 'older-id' },
        { error: { type: 'CurrentException' }, id: 'event-id' },
        { error: { modules, type: 'NewerException' }, id: 'newer-id' }
    ];

    let client: QueryClient;

    async function openOlderEventAndSearchModules() {
        const view = render(DetailSheetHarness, { client, eventId: 'older-id', onError: vi.fn(), sheet: 'event' });
        await fireEvent.click(await screen.findByRole('tab', { name: 'Exception' }));
        await fireEvent.input(screen.getByRole('searchbox', { name: 'Search modules' }), { target: { value: 'tools' } });
        return view;
    }

    beforeEach(() => {
        accessToken.current = 'test-token';
        client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
        mocks.getJSON.mockImplementation(async (path: string) => {
            const index = stackEvents.findIndex(({ id }) => path === `events/${id}`);
            const event = stackEvents[index];
            if (!event) {
                return { data: { id: path.split('/').pop() } };
            }

            const next = stackEvents[index + 1];
            const previous = stackEvents[index - 1];
            return {
                data: {
                    data: { '@error': event.error },
                    date: '2026-01-01T00:00:00Z',
                    id: event.id,
                    organization_id: 'organization-id',
                    project_id: 'project-id',
                    stack_id: 'stack-id',
                    type: 'error'
                },
                meta: {
                    links: {
                        next: next && { url: `https://localhost/events/${next.id}` },
                        previous: previous && { url: `https://localhost/events/${previous.id}` }
                    }
                }
            };
        });
    });

    afterEach(() => {
        client.clear();
        accessToken.current = null;
    });

    it.each([
        ['Older event', 'OlderException', 'Newer event'],
        ['Newer event', 'NewerException', 'Older event']
    ])('%s opens the neighboring event on the same tab and stops at the end of the stack', async (button, errorType, oppositeButton) => {
        // Arrange
        render(DetailSheetHarness, { client, onError: vi.fn(), sheet: 'event' });
        await fireEvent.click(await screen.findByRole('tab', { name: 'Exception' }));

        // Act
        await fireEvent.click(screen.getByRole('button', { name: button }));

        // Assert
        expect(await screen.findByRole('cell', { name: errorType })).toBeVisible();
        expect(screen.getByRole('tab', { name: 'Exception' })).toHaveAttribute('aria-selected', 'true');
        expect(screen.getByRole('button', { name: button })).toBeDisabled();
        expect(screen.getByRole('button', { name: oppositeButton })).toBeEnabled();
    });

    it('keeps the module search while stepping through the stack, past an event without modules', async () => {
        // Arrange
        await openOlderEventAndSearchModules();

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Newer event' }));
        await screen.findByRole('cell', { name: 'CurrentException' });
        await fireEvent.click(screen.getByRole('button', { name: 'Newer event' }));
        await screen.findByRole('cell', { name: 'NewerException' });

        // Assert
        expect(screen.getByRole('searchbox', { name: 'Search modules' })).toHaveValue('tools');
        expect(screen.queryByRole('cell', { name: 'Example.App' })).not.toBeInTheDocument();
    });

    it('clears the module search when another event opens any other way', async () => {
        // Arrange
        const { rerender } = await openOlderEventAndSearchModules();

        // Act
        await rerender({ eventId: 'newer-id' });
        await screen.findByRole('cell', { name: 'NewerException' });

        // Assert
        expect(screen.getByRole('searchbox', { name: 'Search modules' })).toHaveValue('');
        expect(screen.getByRole('cell', { name: 'Example.App' })).toBeVisible();
    });
});
