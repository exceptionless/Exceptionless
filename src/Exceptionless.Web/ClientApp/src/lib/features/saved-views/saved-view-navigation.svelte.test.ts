import type { QueryClient } from '@tanstack/svelte-query';

import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { organization } from '#features/organizations/context.svelte.ts';
import { ChangeType } from '#features/websockets/models.ts';
import { shallowRouting } from '#shared/shallow-routing.test-fake.svelte.ts';

import type { SavedView, UpdateSavedView } from './models';

import { invalidateSavedViewQueries } from './api.svelte';
import SavedViewNavigationTestHarness from './saved-view-navigation.test-harness.svelte';

const mocks = vi.hoisted(() => ({ getJSON: vi.fn(), patchJSON: vi.fn(), toast: { error: vi.fn(), info: vi.fn(), success: vi.fn() } }));

vi.mock('$app/navigation', async () => (await import('#shared/shallow-routing.test-fake.svelte.ts')).shallowRouting);
vi.mock('$app/state', async () => (await import('#shared/shallow-routing.test-fake.svelte.ts')).shallowRouting);
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ getJSON: mocks.getJSON, patchJSON: mocks.patchJSON })
}));
vi.mock('#features/auth/index.svelte.ts', () => ({ accessToken: { current: 'token_123' } }));
vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));

const errorsView = { id: 'view-1', name: 'Errors', organization_id: 'organization-1', slug: 'errors', view_type: 'events' } as SavedView;
const otherView = { ...errorsView, id: 'view-2', name: 'Other errors', slug: 'other' };

describe('saved view navigation', () => {
    const applyFilters = vi.fn();
    let client: QueryClient;
    let savedViews: SavedView[];

    beforeEach(() => {
        organization.current = 'organization-1';
        savedViews = [errorsView, otherView];
        mocks.getJSON.mockImplementation(async (url: string) => ({
            data: url === 'users/me' ? { id: 'user-1' } : url.endsWith('/saved-views/events') ? savedViews : []
        }));
    });

    afterEach(async () => {
        cleanup();
        client.clear();
        organization.current = undefined;
        sessionStorage.clear();
        vi.resetAllMocks();
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    async function open(url: string, status: string, props = {}): Promise<void> {
        shallowRouting.reset(url);
        client = render(SavedViewNavigationTestHarness, { applyFilters, ...props }).component.client;
        await waitForStatus(status);
    }

    /** Navigates from the current page, as a link does. */
    async function navigate(url: string): Promise<void> {
        shallowRouting.beforeLeaving('link', url);
        shallowRouting.visit(url);
        await shallowRouting.flush();
        shallowRouting.afterNavigating('link');
    }

    function waitForStatus(status: string): Promise<void> {
        return vi.waitFor(() => expect(screen.getByRole('status', { hidden: true })).toHaveTextContent(status));
    }

    describe('opening a view', () => {
        it.each([
            { status: 'Errors ready', url: '/event/errors' },
            { status: 'Other errors ready', url: '/event?saved=view-2' },
            { status: 'No view', url: '/event' }
        ])('shows $status at $url', async ({ status, url }) => {
            // Arrange
            shallowRouting.reset(url);

            // Act
            client = render(SavedViewNavigationTestHarness, { applyFilters }).component.client;

            // Assert
            await waitForStatus(status);
        });

        it('shows the view as the page normalizes it', async () => {
            // Arrange
            const normalizeSavedView = (view: SavedView) => ({ ...view, name: `${view.name} (normalized)` });

            // Act
            await open('/event/errors', 'Errors (normalized) ready', { normalizeSavedView });

            // Assert
            expect(screen.getByRole('status')).toHaveTextContent('Errors (normalized) ready');
        });

        it.each(['/event/unknown', '/event?saved=unknown'])('checks a newer list before it reports %s as missing', async (url) => {
            // Arrange
            shallowRouting.reset(url);

            // Act
            client = render(SavedViewNavigationTestHarness, { applyFilters }).component.client;

            // Assert
            await waitForStatus('Missing');
            expect(mocks.getJSON.mock.calls.filter(([path]) => String(path).endsWith('/saved-views/events')).length).toBeGreaterThan(1);
        });

        it('returns to the page when the open view is deleted elsewhere', async () => {
            // Arrange
            const removedView = { ...errorsView, id: 'view-removed', slug: 'removed' };
            savedViews = [removedView];
            await open('/event/removed', 'Errors ready');
            savedViews = [];

            // Act
            await invalidateSavedViewQueries(client, {
                change_type: ChangeType.Removed,
                data: {},
                id: removedView.id,
                organization_id: 'organization-1',
                type: 'SavedView'
            });

            // Assert
            await vi.waitFor(() => expect(shallowRouting.goto).toHaveBeenCalledWith('/event', { replace: true }));
            expect(mocks.toast.info).toHaveBeenCalledExactlyOnceWith('This view was deleted.');
        });
    });

    describe('navigating with a view open', () => {
        beforeEach(async () => {
            await open('/event/errors?time=30d', 'Errors ready');
            applyFilters.mockClear();
        });

        it('applies the filters of the new URL when they differ', async () => {
            // Arrange
            const url = '/event/errors?time=90d';

            // Act
            await navigate(url);

            // Assert
            await vi.waitFor(() => expect(applyFilters).toHaveBeenCalledOnce());
            await waitForStatus('Errors ready');
        });

        it('compares with the URL the user saw instead of the one the page rendered', async () => {
            // Arrange
            await shallowRouting.goto('/event/errors?time=7d', { shallow: true });
            applyFilters.mockClear();

            // Act
            await navigate('/event/errors?time=30d');

            // Assert
            await vi.waitFor(() => expect(applyFilters).toHaveBeenCalledOnce());
        });

        it.each([
            { reason: 'only other parts of the URL change', url: '/event/errors?time=30d#latest' },
            { reason: 'the page changes', url: '/event' }
        ])('does not apply filters again when $reason', async ({ url }) => {
            // Arrange
            applyFilters.mockClear();

            // Act
            await navigate(url);
            // Filters are applied after a zero-delay timer.
            await new Promise((resolve) => window.setTimeout(resolve, 20));

            // Assert
            expect(applyFilters).not.toHaveBeenCalled();
        });

        it('opens another view', async () => {
            // Arrange
            const url = '/event/other';

            // Act
            await navigate(url);

            // Assert
            await waitForStatus('Other errors ready');
        });
    });

    it('opens another view that the page finds by ID', async () => {
        // Arrange
        await open('/event?saved=view-1', 'Errors ready');

        // Act
        await navigate('/event?saved=view-2');

        // Assert
        await waitForStatus('Other errors ready');
    });

    describe('renaming the open view', () => {
        beforeEach(async () => {
            await open('/event/errors', 'Errors ready');
        });

        async function rename(name: string): Promise<void> {
            await fireEvent.click(screen.getByRole('button', { name: 'View' }));
            await fireEvent.click(await screen.findByRole('menuitem', { name: 'Rename' }));
            await fireEvent.input(await screen.findByLabelText('Name'), { target: { value: name } });
            await fireEvent.input(screen.getByLabelText('URL name'), { target: { value: 'errors' } });
            await fireEvent.click(screen.getByRole('button', { name: 'Rename' }));
        }

        it('shows the new name and closes the dialog', async () => {
            // Arrange
            mocks.patchJSON.mockImplementation(async (_url: string, changes: UpdateSavedView) => ({ data: { ...errorsView, ...changes } }));

            // Act
            await rename('Failures');

            // Assert
            await vi.waitFor(() => expect(mocks.toast.success).toHaveBeenCalledExactlyOnceWith('View renamed to "Failures".'));
            await waitForStatus('Failures ready');
            await vi.waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
            expect(mocks.patchJSON).toHaveBeenCalledExactlyOnceWith('saved-views/view-1', { name: 'Failures', slug: 'errors' });
        });

        it.each([
            { error: { errors: { general: ['The URL name is taken.'] }, title: 'Invalid' }, message: 'The URL name is taken.' },
            { error: { title: 'Not allowed' }, message: 'Not allowed' },
            { error: {}, message: 'Failed to rename view. Please try again.' }
        ])('keeps the dialog open and shows "$message" when saving fails', async ({ error, message }) => {
            // Arrange
            mocks.patchJSON.mockRejectedValue(error);

            // Act
            await rename('Failures');

            // Assert
            await vi.waitFor(() => expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith(message));
            expect(screen.getByLabelText('Name')).toHaveValue('Failures');
            expect(mocks.toast.success).not.toHaveBeenCalled();
            await waitForStatus('Errors ready');
        });
    });
});
