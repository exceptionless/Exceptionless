import { FetchClient } from '@foundatiofx/fetchclient';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { PERSISTENT_EVENT_DELETE_RECONCILE_EVENT } from '#features/events/api.svelte.ts';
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

let events: { id: number; organizationId: string }[];
let nextResponse: Promise<void> | undefined;
let responseTime: number;

function addEvent(id: number, organizationId = 'organization-a') {
    events.push({ id, organizationId });
}

async function clickToggle(name: 'Pause' | 'Resume') {
    await fireEvent.click(screen.getByTitle(`${name} streaming updates`));
    await settle();
}

function deleteEvent(id: number) {
    events = events.filter((event) => event.id !== id);
}

/** Answers with the organization's events, newest first. */
async function fetchEvents(input: Request | string | URL): Promise<Response> {
    const { pathname } = new URL(input instanceof Request ? input.url : input);
    const result = events.filter((event) => pathname.includes(`/${event.organizationId}/`)).reverse();

    // The data is as old as the request, even when the test holds the response.
    const held = nextResponse;
    nextResponse = undefined;
    await held;
    await new Promise((resolve) => setTimeout(resolve, responseTime));

    return Response.json(
        result.map(({ id }) => ({ data: { Message: `event-${id}` }, date: '2026-01-01T00:00:00Z', id: `${id}`, template_key: 'event-simple-summary' }))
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
        responseTime = 0;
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
        { name: 'while disconnected', update: reconnect },
        {
            name: 'from this tab',
            update: async () => {
                document.dispatchEvent(new CustomEvent(PERSISTENT_EVENT_DELETE_RECONCILE_EVENT));
                await settle(NOTIFICATION_DELAY);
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

    it('hides a deleted event that the API still returns when the Stream resumes', async () => {
        // Arrange
        await clickToggle('Pause');

        // Act
        await notify(ChangeType.Removed, 1);
        await clickToggle('Resume');

        // Assert
        expect(rows()).toEqual(['event-2']);
    });

    it('shows a new event that the API returns only after the Stream resumes', async () => {
        // Arrange
        await clickToggle('Pause');

        // Act
        await notify(ChangeType.Added, 3);
        await clickToggle('Resume');
        addEvent(3);
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2', 'event-3']);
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
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2', 'event-3']);
    });

    it.each([
        { interval: 2000, loadTime: 0 },
        { interval: 6000, loadTime: 8000 }
    ])('shows new events while one arrives every $interval ms and a load takes $loadTime ms', async ({ interval, loadTime }) => {
        // Arrange
        responseTime = loadTime;

        // Act
        for (const id of [3, 4, 5, 6, 7]) {
            addEvent(id);
            await notify(ChangeType.Added, id);
            await settle(interval);
        }

        // Assert
        expect(rows()).toContain('event-3');
    });

    it('loads every 5 seconds while events arrive just under 5 seconds apart', async () => {
        // Arrange
        const waitForNextEvent = 4850;

        // Act
        for (const id of [3, 4, 5]) {
            addEvent(id);
            await notify(ChangeType.Added, id);
            await settle(waitForNextEvent);
        }

        addEvent(6);
        await notify(ChangeType.Added, 6);
        await settle(400);

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2', 'event-3', 'event-4', 'event-5', 'event-6']);
    });

    it('keeps the same rows while paused', async () => {
        // Arrange
        addEvent(3);
        const release = holdNextResponse();
        await reconnect();
        await clickToggle('Pause');

        // Act
        await release();
        await reconnect();

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2']);
    });

    it("resumes with only the new organization's events when the organization changes while paused", async () => {
        // Arrange
        addEvent(3, 'organization-b');
        await clickToggle('Pause');

        // Act
        organization.current = 'organization-b';
        await settle();

        // Assert
        expect(rows()).toEqual(['event-3']);
    });
});
