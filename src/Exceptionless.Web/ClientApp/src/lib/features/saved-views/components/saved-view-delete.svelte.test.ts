import type { QueryClient } from '@tanstack/svelte-query';

import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { organization } from '#features/organizations/context.svelte.ts';
import { ChangeType } from '#features/websockets/models.ts';
import { shallowRouting } from '#shared/shallow-routing.test-fake.svelte.ts';

import type { SavedView } from '../models';

import { invalidateSavedViewQueries } from '../api.svelte';
import SavedViewDeleteTestHarness from './saved-view-delete.test-harness.svelte';

const mocks = vi.hoisted(() => ({ deleteJSON: vi.fn(), getJSON: vi.fn(), toast: { error: vi.fn(), info: vi.fn(), success: vi.fn() } }));

vi.mock('$app/navigation', async () => (await import('#shared/shallow-routing.test-fake.svelte.ts')).shallowRouting);
vi.mock('$app/state', async () => (await import('#shared/shallow-routing.test-fake.svelte.ts')).shallowRouting);
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ deleteJSON: mocks.deleteJSON, getJSON: mocks.getJSON })
}));
vi.mock('#features/auth/index.svelte.ts', () => ({ accessToken: { current: 'token_123' } }));
vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));

describe('deleting the open saved view', () => {
    let client: QueryClient | undefined;
    let savedView: SavedView;
    let savedViews: SavedView[];
    let viewNumber = 0;

    beforeEach(() => {
        organization.current = 'organization-1';
        // Deleted view IDs are remembered for the life of the app, so each test needs its own view.
        savedView = {
            columns: { user: { visible: false } },
            created_by_user_id: 'user-1',
            created_utc: '2026-01-01T00:00:00Z',
            id: `view-${++viewNumber}`,
            name: 'Errors',
            organization_id: 'organization-1',
            show_chart: false,
            show_stats: false,
            slug: 'errors',
            updated_utc: '2026-01-01T00:00:00Z',
            version: 1,
            view_type: 'events'
        };
        savedViews = [savedView];
        mocks.getJSON.mockImplementation(async (url: string) => ({
            data: url === 'users/me' ? { id: 'user-1' } : url.endsWith('/saved-views/events') ? savedViews : []
        }));
        mocks.deleteJSON.mockImplementation(async () => {
            savedViews = [];
            return { data: { workers: [] } };
        });
    });

    afterEach(async () => {
        cleanup();
        client?.clear();
        organization.current = undefined;
        vi.resetAllMocks();
        // Bits UI unlocks body scrolling shortly after an overlay unmounts.
        await vi.waitFor(() => expect(document.body.style.overflow).toBe(''), { interval: 5 });
    });

    async function openView(url: string, baseHref?: string): Promise<void> {
        shallowRouting.reset(url);
        client = render(SavedViewDeleteTestHarness, { baseHref }).component.client;
        await vi.waitFor(() => expect(screen.getByLabelText('Open view')).toHaveTextContent('Errors'));
        await vi.waitFor(() => expect(screen.getByLabelText('Panels')).toHaveTextContent('No chart, no stats'));
        await vi.waitFor(() => expect(screen.getByLabelText('User column')).toHaveTextContent('Hidden'));
    }

    async function deleteView(): Promise<void> {
        await fireEvent.click(screen.getByRole('button', { name: 'View' }));
        await fireEvent.click(await screen.findByRole('menuitem', { name: 'Delete "Errors"' }));
        await fireEvent.click(await screen.findByRole('button', { name: 'Delete' }));
    }

    async function removeViewElsewhere(): Promise<void> {
        savedViews = [];
        await invalidateSavedViewQueries(client!, {
            change_type: ChangeType.Removed,
            id: savedView.id,
            organization_id: 'organization-1',
            type: 'SavedView'
        } as Parameters<typeof invalidateSavedViewQueries>[1]);
    }

    it('opens the list with the default panels and columns', async () => {
        // Arrange
        await openView('/event/errors', '/event');

        // Act
        await deleteView();

        // Assert
        await vi.waitFor(() => expect(mocks.toast.success).toHaveBeenCalledExactlyOnceWith('View "Errors" deleted.'));
        expect(mocks.deleteJSON).toHaveBeenCalledExactlyOnceWith(`saved-views/${savedView.id}`);
        expect(shallowRouting.goto).toHaveBeenCalledExactlyOnceWith('/event', undefined);
        expect(screen.getByLabelText('Panels')).toHaveTextContent('Chart, stats');
        expect(screen.getByLabelText('User column')).toHaveTextContent('Visible');
    });

    it('opens the view again with the changed filters when the delete fails', async () => {
        // Arrange
        await openView('/event/errors', '/event');
        mocks.deleteJSON.mockRejectedValueOnce(new Error('delete failed'));

        // Act
        await deleteView();

        // Assert
        await vi.waitFor(() => expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith('Failed to delete view. Please try again.'));
        expect(shallowRouting.goto).toHaveBeenLastCalledWith('/event/errors');
        expect(JSON.parse(screen.getByLabelText('Query parameters').textContent ?? '')).toEqual({ filter: 'level:error', saved: null });
        await vi.waitFor(() => expect(screen.getByLabelText('Open view')).toHaveTextContent('Errors'));
    });

    it('replaces the history entry when the view is deleted elsewhere', async () => {
        // Arrange
        await openView('/event/errors', '/event');

        // Act
        await removeViewElsewhere();

        // Assert
        await vi.waitFor(() => expect(mocks.toast.info).toHaveBeenCalledExactlyOnceWith('This view was deleted.'));
        expect(shallowRouting.goto).toHaveBeenCalledExactlyOnceWith('/event', { replace: true });
    });

    it.each([
        { act: deleteView, expectedHistory: 'default', reason: 'the user deletes the view' },
        { act: removeViewElsewhere, expectedHistory: 'replace', reason: 'the view is deleted elsewhere' }
    ])('clears the query parameters on a page without view addresses when $reason', async ({ act, expectedHistory }) => {
        // Arrange
        await openView(`/stream?saved=${savedView.id}`);

        // Act
        await act();

        // Assert
        await vi.waitFor(() => expect(JSON.parse(screen.getByLabelText('Query parameters').textContent ?? '')).toEqual({ filter: null, saved: null }));
        expect(screen.getByLabelText('Query parameters history')).toHaveTextContent(expectedHistory);
        expect(shallowRouting.goto).not.toHaveBeenCalled();
        expect(screen.getByLabelText('Open view')).toHaveTextContent('None');
        expect(screen.getByLabelText('Panels')).toHaveTextContent('Chart, stats');
    });

    it('selects the view again when the delete fails on a page without view addresses', async () => {
        // Arrange
        await openView(`/stream?saved=${savedView.id}`);
        mocks.deleteJSON.mockRejectedValueOnce(new Error('delete failed'));

        // Act
        await deleteView();

        // Assert
        await vi.waitFor(() => expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith('Failed to delete view. Please try again.'));
        expect(JSON.parse(screen.getByLabelText('Query parameters').textContent ?? '')).toEqual({ filter: null, saved: savedView.id });
    });
});
