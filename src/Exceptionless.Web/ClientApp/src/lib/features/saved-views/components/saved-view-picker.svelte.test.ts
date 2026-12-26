import { QueryClient } from '@tanstack/svelte-query';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { organization } from '#features/organizations/context.svelte.ts';
import { shallowRouting } from '#shared/shallow-routing.test-fake.svelte.ts';

import type { SavedView, UpdateSavedView } from '../models';

import SavedViewPickerTestHarness from './saved-view-picker.test-harness.svelte';

const mocks = vi.hoisted(() => ({ getJSON: vi.fn(), patchJSON: vi.fn(), toast: { error: vi.fn(), success: vi.fn() } }));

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
const renamedHref = '/event/failures?time=30d&project=project-1#latest';

describe('SavedViewPicker rename', () => {
    let client: QueryClient;
    let savedViews: SavedView[];

    beforeEach(async () => {
        organization.current = 'organization-1';
        savedViews = [errorsView, otherView];
        client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
        shallowRouting.reset('/event/errors?time=30d&project=project-1#latest');
        mocks.getJSON.mockImplementation(async (url: string) => ({
            data: url === 'users/me' ? { id: 'user-1' } : url.endsWith('/saved-views/events') ? savedViews : []
        }));
        mocks.patchJSON.mockImplementation(async (_url: string, changes: UpdateSavedView) => {
            const renamedView = { ...errorsView, ...changes } as SavedView;
            savedViews = [renamedView, otherView];
            return { data: renamedView };
        });
        render(SavedViewPickerTestHarness, { client });
        await screen.findByText('Errors ready');
    });

    afterEach(async () => {
        cleanup();
        client.clear();
        organization.current = undefined;
        Object.assign(shallowRouting.navigating, { to: undefined });
        vi.resetAllMocks();
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    async function enterName(name: string, slug?: string): Promise<void> {
        await fireEvent.click(screen.getByRole('button', { name: 'View' }));
        await fireEvent.click(await screen.findByRole('menuitem', { name: 'Rename' }));
        await fireEvent.input(await screen.findByLabelText('Name'), { target: { value: name } });
        if (slug) {
            await fireEvent.input(screen.getByLabelText('URL name'), { target: { value: slug } });
        }
    }

    async function rename(name: string, slug?: string): Promise<void> {
        await enterName(name, slug);
        await fireEvent.click(screen.getByRole('button', { name: 'Rename' }));
    }

    it('follows the new URL with the visible filters while the view stays open', async () => {
        // Arrange
        let statusWhileNavigating: null | string = null;
        shallowRouting.goto.mockImplementationOnce(async (href) => {
            // The page sees the renamed list before the route changes.
            await shallowRouting.flush();
            statusWhileNavigating = screen.getByRole('status', { hidden: true }).textContent;
            shallowRouting.visit(href.toString());
        });

        // Act
        await rename('Failures', 'failures');

        // Assert
        await vi.waitFor(() => expect(mocks.toast.success).toHaveBeenCalledExactlyOnceWith('View renamed to "Failures".'));
        expect(shallowRouting.goto).toHaveBeenCalledExactlyOnceWith(renamedHref, { replace: true });
        expect(statusWhileNavigating).toBe('Failures ready');
        expect(screen.getByText('Failures ready')).toBeInTheDocument();

        // Act: go Back to an entry that a filter change left under the old URL.
        shallowRouting.visit('/event/errors');
        await shallowRouting.flush();

        // Assert
        expect(screen.getByText('Failures ready')).toBeInTheDocument();
    });

    it('saves the entered name when the view changes elsewhere while the dialog is open', async () => {
        // Arrange
        await enterName('Failures', 'failures');
        savedViews = [{ ...errorsView, time: '[now-30d TO now]' }, otherView];

        // Act
        await client.invalidateQueries();
        await fireEvent.click(screen.getByRole('button', { name: 'Rename' }));

        // Assert
        await vi.waitFor(() => expect(mocks.patchJSON).toHaveBeenCalledExactlyOnceWith('saved-views/view-1', { name: 'Failures', slug: 'failures' }));
    });

    it('keeps a custom URL name when only the name changes', async () => {
        // Arrange
        shallowRouting.visit('/event/other');
        await screen.findByText('Other errors ready');

        // Act
        await rename('Failures');

        // Assert
        await vi.waitFor(() => expect(mocks.patchJSON).toHaveBeenCalledExactlyOnceWith('saved-views/view-2', { name: 'Failures', slug: 'other' }));
    });

    it.each([
        { reason: 'only the name changed', slug: 'errors', whileSaving: () => undefined },
        { reason: 'the user opened another view while saving', slug: 'failures', whileSaving: () => shallowRouting.visit('/event/other') },
        {
            reason: 'the user is leaving the view while saving',
            slug: 'failures',
            whileSaving: () => Object.assign(shallowRouting.navigating, { to: { url: new URL('/stack', window.location.href) } })
        }
    ])('does not navigate when $reason', async ({ slug, whileSaving }) => {
        // Arrange
        const save = Promise.withResolvers<{ data: SavedView }>();
        mocks.patchJSON.mockReturnValueOnce(save.promise);
        await rename('Failures', slug);

        // Act
        whileSaving();
        save.resolve({ data: { ...errorsView, name: 'Failures', slug } });

        // Assert
        await vi.waitFor(() => expect(mocks.toast.success).toHaveBeenCalledExactlyOnceWith('View renamed to "Failures".'));
        expect(shallowRouting.goto).not.toHaveBeenCalled();
    });

    it.each([
        { href: '/event/failures?time=90d', reason: 'with the current filters while the view is still open', replace: true, visited: '/event/errors?time=90d' },
        { href: '/event/failures', reason: 'as a new entry after the user moved elsewhere', replace: false, visited: '/stack' }
    ])('offers the new URL after a failed navigation and opens it $reason', async ({ href, replace, visited }) => {
        // Arrange
        shallowRouting.goto.mockRejectedValueOnce(new Error('navigation failed'));

        // Act
        await rename('Failures', 'failures');

        // Assert
        await vi.waitFor(() =>
            expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith('View renamed, but the new URL could not be opened.', {
                action: { label: 'Open renamed view', onClick: expect.any(Function) }
            })
        );
        expect(shallowRouting.goto).toHaveBeenCalledExactlyOnceWith(renamedHref, { replace: true });
        expect(screen.queryByRole('dialog', { name: 'Rename View' })).not.toBeInTheDocument();
        expect(screen.getByText('Failures ready')).toBeInTheDocument();

        // Act
        shallowRouting.visit(visited);
        await mocks.toast.error.mock.calls[0]![1].action.onClick();

        // Assert
        expect(shallowRouting.goto).toHaveBeenCalledTimes(2);
        expect(shallowRouting.goto).toHaveBeenLastCalledWith(href, { replace });
        expect(mocks.patchJSON).toHaveBeenCalledOnce();
    });
});
