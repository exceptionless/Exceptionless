import { FetchClient } from '@foundatiofx/fetchclient';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { upgradeRequiredDialog } from '#features/billing/upgrade-required.svelte.ts';
import { PERSISTENT_EVENT_DELETE_RECONCILE_EVENT } from '#features/events/api.svelte.ts';
import { organization } from '#features/organizations/context.svelte.ts';
import { ChangeType } from '#features/websockets/models.ts';
import { shallowRouting } from '#shared/shallow-routing.test-fake.svelte.ts';

import StreamPage from './+page.svelte';

const mocks = vi.hoisted(() => ({ useFetchClient: vi.fn(), useSavedViews: vi.fn() }));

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
    useSavedViews: mocks.useSavedViews
}));

/** Longer than the page waits after a notification before it loads events. */
const NOTIFICATION_DELAY = 6000;

const savedViews = $state<{ activeSavedView?: { id: string; name: string }; hydratedSavedViewId?: string; isEnabled: boolean }>({ isEnabled: false });

let events: { id: number; organizationId: string }[];
let nextError: undefined | { status: number; title: string };
let nextResponse: Promise<void> | undefined;
let requests: string[];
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

/** Answers with a page of the organization's events that are newer than the cursor, newest first. */
async function fetchEvents(input: Request | string | URL): Promise<Response> {
    const { pathname, searchParams } = new URL(input instanceof Request ? input.url : input);
    requests.push(pathname);

    if (nextError) {
        const { status, title } = nextError;
        nextError = undefined;
        return Response.json({ errors: { general: [title] }, status, title }, { headers: { 'Content-Type': 'application/problem+json' }, status });
    }

    const before = Number(searchParams.get('before') ?? 0);
    const result = events
        .filter((event) => pathname.includes(`/${event.organizationId}/`) && event.id > before)
        .reverse()
        .slice(0, Number(searchParams.get('limit')));

    // The data is as old as the request, even when the test holds the response.
    const held = nextResponse;
    nextResponse = undefined;
    await held;
    await new Promise((resolve) => setTimeout(resolve, responseTime));

    return Response.json(
        result.map(({ id }) => ({ data: { Message: `event-${id}` }, date: '2026-01-01T00:00:00Z', id: `${id}`, template_key: 'event-simple-summary' })),
        { headers: result[0] ? { Link: `<http://localhost${pathname}?before=${result[0].id}>; rel="previous"` } : {} }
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

async function notify(change_type: ChangeType, id: number, organization_id = organization.current) {
    document.dispatchEvent(new CustomEvent('PersistentEventChanged', { detail: { change_type, id: `${id}`, organization_id } }));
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
    beforeEach(() => {
        vi.useFakeTimers();
        shallowRouting.reset('/stream');
        organization.current = 'organization-a';
        savedViews.activeSavedView = undefined;
        savedViews.hydratedSavedViewId = undefined;
        events = [];
        nextError = undefined;
        nextResponse = undefined;
        requests = [];
        responseTime = 0;
        addEvent(1);
        addEvent(2);
        mocks.useFetchClient.mockReturnValue(new FetchClient({ baseUrl: 'http://localhost/api/v2/', fetch: fetchEvents }));
        mocks.useSavedViews.mockReturnValue(savedViews);
    });

    afterEach(() => {
        cleanup();
        upgradeRequiredDialog.reset();
        vi.useRealTimers();
    });

    async function renderPage() {
        const page = render(StreamPage);
        await settle();
        return page;
    }

    it('shows an event after its notification', async () => {
        // Arrange
        await renderPage();
        addEvent(3);

        // Act
        await notify(ChangeType.Added, 3);
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2', 'event-3']);
    });

    it.each([ChangeType.Added, ChangeType.Removed])("ignores another organization's %s notifications", async (changeType) => {
        // Arrange
        await renderPage();
        requests = [];

        // Act
        await notify(changeType, 3, 'organization-b');
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(requests).toEqual([]);
    });

    it.each(['streaming', 'paused'])('drops a deleted row at once while %s', async (state) => {
        // Arrange
        await renderPage();
        if (state === 'paused') {
            await clickToggle('Pause');
        }

        requests = [];

        // Act
        await notify(ChangeType.Removed, 1);

        // Assert
        expect(rows()).toEqual(['event-2']);
        expect(requests).toEqual([]);
    });

    it('keeps its rows when an event it does not show is deleted', async () => {
        // Arrange
        await renderPage();

        // Act
        await notify(ChangeType.Removed, 9);

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2']);
    });

    it('loads events after the last row is deleted', async () => {
        // Arrange
        deleteEvent(2);
        await renderPage();
        deleteEvent(1);
        addEvent(3);

        // Act
        await notify(ChangeType.Removed, 1);
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(rows()).toEqual(['event-3']);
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
        await renderPage();
        deleteEvent(1);
        addEvent(3);

        // Act
        await update();

        // Assert
        expect(rows()).toEqual(['event-2', 'event-3']);
    });

    it('hides a deleted event that the API still returns when the Stream resumes', async () => {
        // Arrange
        await renderPage();
        await clickToggle('Pause');

        // Act
        await notify(ChangeType.Removed, 1);
        await clickToggle('Resume');

        // Assert
        expect(rows()).toEqual(['event-2']);
    });

    it('forgets a deleted event once the API has had time to drop it', async () => {
        // Arrange
        await renderPage();
        await notify(ChangeType.Removed, 1);
        await settle(NOTIFICATION_DELAY * 2);

        // Act
        await reconnect();

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2']);
    });

    it('shows a new event that the API returns only after the Stream resumes', async () => {
        // Arrange
        await renderPage();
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
        await renderPage();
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
        { interval: 3000, loadTime: 8000 },
        { interval: 6000, loadTime: 8000 }
    ])('shows new events while one arrives every $interval ms and a load takes $loadTime ms', async ({ interval, loadTime }) => {
        // Arrange
        await renderPage();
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
        await renderPage();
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
        await renderPage();
        addEvent(3);
        const release = holdNextResponse();
        await notify(ChangeType.Added, 3);
        await settle(NOTIFICATION_DELAY);
        await clickToggle('Pause');

        // Act
        await release();
        await reconnect();
        await notify(ChangeType.Added, 3);
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2']);
    });

    it('shows the events that arrived while paused after it resumes', async () => {
        // Arrange
        await renderPage();
        await clickToggle('Pause');
        addEvent(3);

        // Act
        await clickToggle('Resume');

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2', 'event-3']);
    });

    it('shows each event once when a refresh is requested during the first load', async () => {
        // Arrange
        const release = holdNextResponse();
        await renderPage();

        // Act
        await reconnect();
        await release();

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2']);
    });

    it("loads only the new organization's events when the organization changes while paused", async () => {
        // Arrange
        addEvent(3, 'organization-b');
        await renderPage();
        await clickToggle('Pause');

        // Act
        organization.current = 'organization-b';
        await settle();

        // Assert
        expect(rows()).toEqual(['event-3']);
    });

    it('requests nothing without an organization', async () => {
        // Arrange
        organization.current = '';

        // Act
        await renderPage();

        // Assert
        expect(requests).toEqual([]);
    });

    it('loads events once the plan is upgraded', async () => {
        // Arrange
        nextError = { status: 426, title: 'Upgrade your plan' };
        await renderPage();
        const { message, organizationId } = upgradeRequiredDialog;

        // Act
        void upgradeRequiredDialog.retryCallback?.();
        await settle();

        // Assert
        expect({ message, organizationId }).toEqual({ message: 'Upgrade your plan', organizationId: 'organization-a' });
        expect(rows()).toEqual(['event-1', 'event-2']);
    });

    it('keeps a dismissed upgrade dialog closed while events keep arriving', async () => {
        // Arrange
        nextError = { status: 426, title: 'Upgrade your plan' };
        await renderPage();
        upgradeRequiredDialog.reset();
        requests = [];

        // Act
        for (const id of [3, 4, 5, 6]) {
            nextError = { status: 426, title: 'Upgrade your plan' };
            await notify(ChangeType.Added, id);
            await settle(2000);
        }

        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(upgradeRequiredDialog.open).toBe(false);
        expect(requests).toEqual([]);
    });

    it('requests nothing until the saved view is applied', async () => {
        // Arrange
        shallowRouting.reset('/stream?saved=view-1');

        // Act
        await renderPage();
        await reconnect();

        // Assert
        expect(requests).toEqual([]);
        expect(rows()).toEqual([]);
    });

    it('loads events once the saved view is applied', async () => {
        // Arrange
        shallowRouting.reset('/stream?saved=view-1');
        await renderPage();

        // Act
        savedViews.activeSavedView = { id: 'view-1', name: 'My view' };
        savedViews.hydratedSavedViewId = 'view-1';
        await settle();

        // Assert
        expect(rows()).toEqual(['event-1', 'event-2']);
    });

    it('requests nothing after the page is closed', async () => {
        // Arrange
        const { unmount } = await renderPage();
        await notify(ChangeType.Added, 3);
        requests = [];

        // Act
        unmount();
        await settle(NOTIFICATION_DELAY);

        // Assert
        expect(requests).toEqual([]);
    });
});
