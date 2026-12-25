import { FetchClient } from '@foundatiofx/fetchclient';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { organization } from '#features/organizations/context.svelte.ts';
import { ChangeType } from '#features/websockets/models.ts';
import { shallowRouting } from '#shared/shallow-routing.test-fake.svelte.ts';

import StreamPage from './+page.svelte';

const mocks = vi.hoisted(() => ({ useFetchClient: vi.fn() }));

vi.mock('$app/env', () => ({ browser: true, building: false }));
vi.mock('$app/navigation', async () => (await import('#shared/shallow-routing.test-fake.svelte.ts')).shallowRouting);
vi.mock('$app/paths', () => ({ resolve: (path: string) => path }));
vi.mock('$app/state', async () => (await import('#shared/shallow-routing.test-fake.svelte.ts')).shallowRouting);
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: mocks.useFetchClient
}));
vi.mock('#features/events/components/event-detail-sheet.svelte', () => ({ default: () => {} }));
vi.mock('#features/events/components/filters/organization-defaults-faceted-filter-builder.svelte', () => ({ default: () => {} }));
vi.mock('#features/onboarding/onboarding-state.svelte.ts', () => ({ useOrganizationOnboarding: () => ({ isAwaitingFirstEvent: false }) }));
vi.mock('#features/saved-views/use-saved-views.svelte.ts', async (importOriginal) => ({
    ...(await importOriginal<typeof import('#features/saved-views/use-saved-views.svelte.ts')>()),
    useSavedViews: () => ({ isEnabled: false })
}));

/** Longer than the page waits after a notification before it loads events. */
const NOTIFICATION_DELAY = 6000;

let events: { id: number; organizationId: string; type: string }[];
let nextResponse: Promise<void> | undefined;

function addEvent(id: number, { organizationId = 'organization-a', type = 'log' } = {}) {
    events.push({ id, organizationId, type });
}

async function clickToggle(name: 'Pause' | 'Resume') {
    await fireEvent.click(screen.getByTitle(`${name} streaming updates`));
    await settle();
}

function deleteEvent(id: number) {
    events = events.filter((event) => event.id !== id);
}

/** Answers as the events endpoint does: newest first, limited to events after the `before` cursor when there is one. */
async function fetchEvents(input: Request | string | URL): Promise<Response> {
    const url = new URL(input instanceof Request ? input.url : input);
    const type = /type:(\w+)/.exec(url.searchParams.get('filter') ?? '')?.[1];
    const result = events
        .filter((event) => url.pathname.includes(`/${event.organizationId}/`) && (!type || event.type === type))
        .filter((event) => event.id > Number(url.searchParams.get('before') ?? 0))
        .reverse();
    const headers = new Headers({ 'Content-Type': 'application/json' });
    if (result[0]) {
        headers.set('Link', `<http://localhost/api/v2/events?before=${result[0].id}>; rel="previous"`);
    }

    // The data is as old as the request, even when the test holds the response.
    const held = nextResponse;
    nextResponse = undefined;
    await held;

    return new Response(
        JSON.stringify(
            result.map(({ id }) => ({ data: { Message: `event-${id}` }, date: '2026-01-01T00:00:00Z', id: `${id}`, template_key: 'event-simple-summary' }))
        ),
        { headers }
    );
}

function holdNextResponse(): () => Promise<void> {
    const { promise, resolve } = Promise.withResolvers<void>();
    nextResponse = promise;
    return async () => {
        resolve();
        await settle();
    };
}

async function notify(change_type: ChangeType, id: number) {
    document.dispatchEvent(new CustomEvent('PersistentEventChanged', { detail: { change_type, id: `${id}`, organization_id: organization.current } }));
    await settle();
}

async function reconnect() {
    document.dispatchEvent(new CustomEvent('refresh'));
    await settle();
}

function rows() {
    return screen.queryAllByText(/^event-\d+$/).map((element) => element.textContent);
}

async function settle(milliseconds = 50) {
    await vi.advanceTimersByTimeAsync(milliseconds);
}

describe('Stream page', () => {
    beforeEach(async () => {
        vi.useFakeTimers();
        shallowRouting.reset('/stream');
        organization.current = 'organization-a';
        events = [];
        nextResponse = undefined;
        addEvent(1);
        addEvent(2);
        mocks.useFetchClient.mockReturnValue(new FetchClient({ baseUrl: 'http://localhost/api/v2/', fetch: fetchEvents }));
        render(StreamPage);
        await settle();
    });

    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it.each([
        {
            name: 'while streaming',
            update: async () => {
                await notify(ChangeType.Removed, 1);
                await settle(NOTIFICATION_DELAY);
            }
        },
        {
            name: 'while paused',
            update: async () => {
                await clickToggle('Pause');
                await notify(ChangeType.Removed, 1);
                await clickToggle('Resume');
            }
        },
        {
            name: 'while paused and disconnected more than once',
            update: async () => {
                await clickToggle('Pause');
                await reconnect();
                await reconnect();
                await clickToggle('Resume');
            }
        },
        {
            name: 'while disconnected when paused during the refresh',
            update: async () => {
                const release = holdNextResponse();
                await reconnect();
                await clickToggle('Pause');
                await release();
                await clickToggle('Resume');
            }
        }
    ])('drops an event deleted $name', async ({ update }) => {
        // Arrange
        deleteEvent(1);
        addEvent(3);

        // Act
        await update();

        // Assert
        expect(rows()).toEqual(['event-2', 'event-3']);
    });

    it('shows an event that arrives during a refresh once', async () => {
        // Arrange
        const release = holdNextResponse();
        await reconnect();
        addEvent(3);

        // Act
        await notify(ChangeType.Added, 3);
        await settle(NOTIFICATION_DELAY);
        await release();

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2', 'event-3']);
    });

    it.each([
        {
            change: async () => {
                await shallowRouting.traverse('/stream?filter=type:error');
                await clickToggle('Resume');
            },
            expected: ['event-3'],
            name: 'filter'
        },
        {
            // Changing the organization also resumes the Stream.
            change: async () => {
                organization.current = 'organization-b';
                await settle();
            },
            expected: ['event-4'],
            name: 'organization'
        }
    ])('shows only matching events after the $name changes while paused', async ({ change, expected }) => {
        // Arrange
        addEvent(3, { type: 'error' });
        addEvent(4, { organizationId: 'organization-b' });
        await clickToggle('Pause');

        // Act
        await change();

        // Assert
        expect(rows()).toEqual(expected);
    });
});
