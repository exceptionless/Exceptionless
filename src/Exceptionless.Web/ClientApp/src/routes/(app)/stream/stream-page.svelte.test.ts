import { FetchClient } from '@foundatiofx/fetchclient';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { organization } from '#features/organizations/context.svelte.ts';
import { ChangeType } from '#features/websockets/models.ts';
import { shallowRouting } from '#shared/shallow-routing.test-fake.svelte.ts';

import StreamPage from './+page.svelte';

const mocks = vi.hoisted(() => ({ useFetchClient: vi.fn() }));

vi.mock('$app/env', () => ({ browser: true, building: false }));
vi.mock('$app/navigation', async () => {
    const { shallowRouting } = await import('#shared/shallow-routing.test-fake.svelte.ts');
    return { afterNavigate: shallowRouting.afterNavigate, beforeNavigate: shallowRouting.beforeNavigate, goto: shallowRouting.goto };
});
vi.mock('$app/paths', () => ({ resolve: (path: string) => path }));
vi.mock('$app/state', async () => {
    const { shallowRouting } = await import('#shared/shallow-routing.test-fake.svelte.ts');
    return { navigating: shallowRouting.navigating, page: shallowRouting.page };
});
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

interface StoredEvent {
    name: string;
    organizationId: string;
    position: number;
    type: string;
}

/** Answers the events endpoint as the API does: newest first, with a `previous` cursor at the newest returned event. */
class EventsApi {
    public requests: URL[] = [];
    private events: StoredEvent[] = [];
    private held: PromiseWithResolvers<void> | undefined;
    private position = 0;

    public add(name: string, { organizationId = 'organization-a', type = 'log' } = {}) {
        this.events.push({ name, organizationId, position: ++this.position, type });
    }

    public fetch = async (input: Request | string | URL): Promise<Response> => {
        const url = new URL(input instanceof Request ? input.url : input);
        this.requests.push(url);

        // Read the data before waiting, so a held response is as old as its request.
        const response = this.respond(url);
        const held = this.held;
        this.held = undefined;
        await held?.promise;
        return response;
    };

    /** Holds the next response and returns a function that releases it. */
    public holdNext(): () => Promise<void> {
        const held = (this.held = Promise.withResolvers<void>());
        return async () => {
            held.resolve();
            await settle();
        };
    }

    public remove(name: string) {
        this.events = this.events.filter((event) => event.name !== name);
    }

    private respond(url: URL): Response {
        const before = url.searchParams.get('before');
        const type = /type:(\w+)/.exec(url.searchParams.get('filter') ?? '')?.[1];
        const events = this.events
            .filter((event) => url.pathname.includes(`/${event.organizationId}/`) && (!type || event.type === type))
            .filter((event) => event.position > Number(before ?? 0));
        const limit = Number(url.searchParams.get('limit'));
        const result = (before ? events.slice(0, limit) : events.slice(-limit)).reverse();
        const headers = new Headers({ 'Content-Type': 'application/json' });
        if (result[0]) {
            const previous = new URL(url);
            previous.searchParams.set('before', String(result[0].position));
            headers.set('Link', `<${previous}>; rel="previous"`);
        }

        return new Response(
            JSON.stringify(
                result.map(({ name }) => ({ data: { Message: name }, date: '2026-01-01T00:00:00Z', id: name, template_key: 'event-simple-summary' }))
            ),
            { headers }
        );
    }
}

let api: EventsApi;

async function clickToggle(name: 'Pause' | 'Resume') {
    await fireEvent.click(screen.getByTitle(`${name} streaming updates`));
    await settle();
}

async function notify(change_type: ChangeType, id?: string) {
    document.dispatchEvent(new CustomEvent('PersistentEventChanged', { detail: { change_type, id, organization_id: organization.current } }));
    await settle();
}

async function reconnect() {
    document.dispatchEvent(new CustomEvent('refresh'));
    await settle();
}

async function renderStream() {
    render(StreamPage);
    await settle();
}

function rows(): (null | string)[] {
    return screen.queryAllByText(/^event-\d+$/).map((element) => element.textContent);
}

async function settle(milliseconds = 50) {
    await vi.advanceTimersByTimeAsync(milliseconds);
}

describe('Stream page', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        shallowRouting.reset('/stream');
        organization.current = 'organization-a';
        api = new EventsApi();
        api.add('event-1');
        api.add('event-2');
        mocks.useFetchClient.mockReturnValue(new FetchClient({ baseUrl: 'http://localhost/api/v2/', fetch: api.fetch }));
    });

    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it.each([
        {
            name: 'while streaming',
            refresh: reconnect
        },
        {
            name: 'when paused through several reconnects',
            refresh: async () => {
                await clickToggle('Pause');
                await reconnect();
                await reconnect();
                await clickToggle('Resume');
            }
        },
        {
            name: 'when paused until the refresh has finished',
            refresh: async () => {
                const release = api.holdNext();
                await reconnect();
                await clickToggle('Pause');
                await release();
                await clickToggle('Resume');
            }
        },
        {
            name: 'when paused and resumed during the refresh',
            refresh: async () => {
                const release = api.holdNext();
                await reconnect();
                await clickToggle('Pause');
                await clickToggle('Resume');
                await release();
            }
        }
    ])('drops an event deleted while disconnected $name', async ({ refresh }) => {
        // Arrange
        await renderStream();
        api.remove('event-1');
        api.add('event-3');

        // Act
        await refresh();

        // Assert
        expect(rows()).toEqual(['event-2', 'event-3']);
    });

    it('refreshes after a reconnect during the first load', async () => {
        // Arrange
        const release = api.holdNext();
        await renderStream();
        api.remove('event-1');

        // Act
        await reconnect();
        await release();

        // Assert
        expect(rows()).toEqual(['event-2']);
    });

    it.each(['before', 'after'])('keeps an event that arrives during a refresh when its load starts %s the refresh finishes', async (order) => {
        // Arrange
        await renderStream();
        api.remove('event-1');
        const release = api.holdNext();
        await reconnect();

        // Act
        api.add('event-3');
        await notify(ChangeType.Added);
        if (order === 'after') {
            await release();
        }
        await settle(NOTIFICATION_DELAY);
        await release();

        // Assert
        expect(rows()).toEqual(['event-2', 'event-3']);
    });

    it('requests only newer events on resume when no refresh is pending', async () => {
        // Arrange
        await renderStream();
        await clickToggle('Pause');
        api.add('event-3');
        api.requests = [];

        // Act
        await clickToggle('Resume');

        // Assert
        expect(api.requests[0]!.searchParams.get('before')).toBe('2');
        expect(rows()).toEqual(['event-1', 'event-2', 'event-3']);
    });

    it.each([
        {
            change: () => shallowRouting.traverse('/stream?filter=type:error'),
            expected: ['event-3'],
            name: 'the filter changes'
        },
        {
            change: async () => {
                await clickToggle('Pause');
                await shallowRouting.traverse('/stream?filter=type:error');
                await clickToggle('Resume');
            },
            expected: ['event-3'],
            name: 'the filter changes while paused'
        },
        {
            change: () => {
                organization.current = 'organization-b';
            },
            expected: ['event-4'],
            name: 'the organization changes'
        },
        {
            // Changing the organization also resumes the Stream.
            change: async () => {
                await clickToggle('Pause');
                organization.current = 'organization-b';
            },
            expected: ['event-4'],
            name: 'the organization changes while paused'
        },
        {
            change: () => shallowRouting.traverse('/stream?limit=5'),
            expected: ['event-1', 'event-2', 'event-3'],
            name: 'the page size grows',
            url: '/stream?limit=1'
        }
    ])('replaces the rows when $name', async ({ change, expected, url = '/stream' }) => {
        // Arrange
        shallowRouting.reset(url);
        api.add('event-3', { type: 'error' });
        api.add('event-4', { organizationId: 'organization-b' });
        await renderStream();

        // Act
        await change();
        await settle();

        // Assert
        expect(rows()).toEqual(expected);
    });

    it('keeps an event removed by a notification out of later loads', async () => {
        // Arrange
        await renderStream();
        api.remove('event-1');
        await notify(ChangeType.Removed, 'event-1');
        api.add('event-3');

        // Act
        await notify(ChangeType.Added, 'event-3');
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(rows()).toEqual(['event-2', 'event-3']);
    });

    it('loads older events after notifications empty the table', async () => {
        // Arrange
        shallowRouting.reset('/stream?limit=1');
        await renderStream();
        api.remove('event-2');

        // Act
        await notify(ChangeType.Removed, 'event-2');
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(rows()).toEqual(['event-1']);
    });
});
