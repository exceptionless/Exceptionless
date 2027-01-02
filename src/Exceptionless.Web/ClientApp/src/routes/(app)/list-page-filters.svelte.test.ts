import { FetchClient } from '@foundatiofx/fetchclient';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { SavedView } from '#features/saved-views/models.ts';

import { organization } from '#features/organizations/context.svelte.ts';
import { shallowRouting } from '#shared/shallow-routing.test-fake.svelte.ts';

import EventsPage from './event/+page.svelte';
import ListPageTestHarness from './list-page.test-harness.svelte';
import SessionsPage from './sessions/+page.svelte';
import StacksPage from './stack/+page.svelte';

const mocks = vi.hoisted(() => ({ useFetchClient: vi.fn(), useSavedViews: vi.fn() }));

vi.mock('$app/env', () => ({ browser: true, building: false }));
vi.mock('$app/navigation', async () => (await import('#shared/shallow-routing.test-fake.svelte.ts')).shallowRouting);
vi.mock('$app/paths', () => ({ resolve: (path: string) => path.replace('/(app)', '') }));
vi.mock('$app/state', async () => (await import('#shared/shallow-routing.test-fake.svelte.ts')).shallowRouting);
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: mocks.useFetchClient
}));
vi.mock('#features/auth/index.svelte.ts', () => ({ accessToken: { current: 'token_123' } }));
vi.mock('#features/events/components/event-detail-sheet.svelte', () => ({ default: () => {} }));
vi.mock('#features/events/components/events-dashboard-chart.svelte', () => ({ default: () => {} }));
vi.mock('#features/sessions/components/sessions-dashboard-chart.svelte', () => ({ default: () => {} }));
vi.mock('#features/stacks/components/stack-detail-sheet.svelte', () => ({ default: () => {} }));
vi.mock('#features/onboarding/onboarding-state.svelte.ts', () => ({ useOrganizationOnboarding: () => ({ isAwaitingFirstEvent: false }) }));
vi.mock('#features/saved-views/use-saved-views.svelte.ts', async (importOriginal) => ({
    ...(await importOriginal<typeof import('#features/saved-views/use-saved-views.svelte.ts')>()),
    useSavedViews: mocks.useSavedViews
}));

const savedViews = $state<{ activeSavedView?: SavedView; columnFormats: object; hydratedSavedViewId?: string; isEnabled: boolean; wrappedColumnIds: string[] }>(
    {
        columnFormats: {},
        isEnabled: false,
        wrappedColumnIds: []
    }
);

const errorsView = {
    filter_definitions: JSON.stringify([
        { term: 'date', type: 'date', value: '[now-7d TO now]' },
        { term: 'message', type: 'string', value: 'timeout' },
        { term: 'source', type: 'string', value: 'api' }
    ]),
    id: 'view-1',
    name: 'Errors',
    slug: 'errors',
    time: '[now-7d TO now]'
} as SavedView;
const otherView = {
    ...errorsView,
    filter_definitions: JSON.stringify([
        { term: 'source', type: 'string', value: 'api' },
        { term: 'date', type: 'date', value: '[now-7d TO now]' }
    ]),
    id: 'view-2',
    name: 'Other errors',
    slug: 'other'
};

async function answer(input: Request | string | URL): Promise<Response> {
    const { pathname } = new URL(input instanceof Request ? input.url : input);
    if (/\/events(\/sessions)?$/.test(pathname)) {
        return Response.json([{ data: { Message: 'event-1' }, date: '2026-01-01T00:00:00Z', id: '1', template_key: 'event-simple-summary' }]);
    }

    if (pathname.endsWith('/duplicate-stacks')) {
        return Response.json([]);
    }

    return Response.json(pathname.endsWith('/organizations/organization-1') ? { has_premium_features: true, id: 'organization-1' } : {});
}

describe.each([
    { keepsSelectionOnViewUpdate: true, name: 'Events', Page: EventsPage, path: '/event' },
    // Any update of the open view clears the selection on Stacks.
    { keepsSelectionOnViewUpdate: false, name: 'Stacks', Page: StacksPage, path: '/stack' },
    { keepsSelectionOnViewUpdate: true, name: 'Sessions', Page: SessionsPage, path: '/sessions' }
])('filters and selection on $name', ({ keepsSelectionOnViewUpdate, Page, path }) => {
    beforeEach(async () => {
        organization.current = 'organization-1';
        Object.assign(shallowRouting.page, { params: {} });
        mocks.useFetchClient.mockReturnValue(new FetchClient({ baseUrl: 'http://localhost/api/v2/', fetch: answer }));
        mocks.useSavedViews.mockReturnValue(savedViews);
        shallowRouting.reset(`${path}/errors`);
        savedViews.activeSavedView = errorsView;
        savedViews.hydratedSavedViewId = errorsView.id;
        render(ListPageTestHarness, { page: Page });
        await fireEvent.click(await screen.findByRole('checkbox', { name: 'Select row' }));
        expect(isRowSelected()).toBe(true);
    });

    afterEach(async () => {
        cleanup();
        organization.current = undefined;
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    function getChips(): (string | undefined)[] {
        return [...document.querySelectorAll('[data-filter-chip] > button')].map((button) => button.textContent?.trim().split(/\s+/)[0]);
    }

    function isRowSelected(): boolean {
        return screen.getByRole('checkbox', { name: 'Select row' }).getAttribute('aria-checked') === 'true';
    }

    async function moveLastChipLeft(): Promise<void> {
        await fireEvent.click(screen.getByRole('button', { name: /^Source/ }));
        await fireEvent.click(await screen.findByRole('button', { name: 'Move filter left' }));
        await shallowRouting.flush();
    }

    it('shows the filters of another view and clears the selection when it opens', async () => {
        // Arrange
        const url = `${path}/other`;

        // Act
        shallowRouting.beforeLeaving('link', url);
        shallowRouting.visit(url);
        savedViews.activeSavedView = otherView;
        await shallowRouting.flush();
        shallowRouting.afterNavigating('link');
        // A view is applied once the page has opened it.
        savedViews.hydratedSavedViewId = otherView.id;
        await shallowRouting.flush();

        // Assert
        expect(getChips()).toEqual(['Source', 'Date']);
        expect(isRowSelected()).toBe(false);
    });

    it('keeps the selection when a filter chip moves', async () => {
        // Arrange
        const url = window.location.href;

        // Act
        await moveLastChipLeft();

        // Assert
        expect(getChips()).toEqual(['Date', 'Source', 'Message']);
        expect(window.location.href).not.toBe(url);
        expect(isRowSelected()).toBe(true);
    });

    it('keeps the chip order but clears the selection when going Back to other filters', async () => {
        // Arrange
        await moveLastChipLeft();

        // Act
        await shallowRouting.traverse(`${window.location.pathname}${window.location.search}&time=30d`);

        // Assert
        expect(getChips()).toEqual(['Date', 'Source', 'Message']);
        expect(screen.getByRole('button', { name: /^Date.*30 days/ })).toBeInTheDocument();
        expect(isRowSelected()).toBe(false);
    });

    it('keeps the filters when the open view is updated', async () => {
        // Arrange
        const updatedView = { ...errorsView, name: 'Failures' };

        // Act
        savedViews.activeSavedView = updatedView;
        await shallowRouting.flush();

        // Assert
        expect(getChips()).toEqual(['Date', 'Message', 'Source']);
        expect(isRowSelected()).toBe(keepsSelectionOnViewUpdate);
    });
});
