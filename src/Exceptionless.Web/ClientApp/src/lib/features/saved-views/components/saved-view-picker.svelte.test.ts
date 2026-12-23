import { QueryClient } from '@tanstack/svelte-query';
import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { organization } from '#features/organizations/context.svelte.ts';
import { shallowRouting } from '#shared/shallow-routing.test-fake.svelte.ts';

import type { SavedView, UpdateSavedView } from '../models';

import { queryKeys } from '../api.svelte';
import SavedViewPickerTestHarness from './saved-view-picker.test-harness.svelte';

const mocks = vi.hoisted(() => ({ getJSON: vi.fn(), patchJSON: vi.fn(), toast: { error: vi.fn(), success: vi.fn() } }));

vi.mock('$app/navigation', async () => {
    const { shallowRouting } = await import('#shared/shallow-routing.test-fake.svelte.ts');
    return { afterNavigate: shallowRouting.afterNavigate, beforeNavigate: shallowRouting.beforeNavigate, goto: shallowRouting.goto };
});
vi.mock('$app/state', async () => {
    const { shallowRouting } = await import('#shared/shallow-routing.test-fake.svelte.ts');
    return { navigating: shallowRouting.navigating, page: shallowRouting.page };
});
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ getJSON: mocks.getJSON, patchJSON: mocks.patchJSON })
}));
vi.mock('#features/auth/index.svelte.ts', () => ({ accessToken: { current: 'token_123' } }));
vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));

const errorsView = { id: 'view-1', name: 'Errors', organization_id: 'organization-1', slug: 'errors', view_type: 'events' } as SavedView;
const otherView = { ...errorsView, id: 'view-2', name: 'Other', slug: 'other' };

describe('SavedViewPicker rename', () => {
    let client: QueryClient;
    let savedViews: SavedView[];

    beforeEach(() => {
        organization.current = 'organization-1';
        savedViews = [errorsView, otherView];
        client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
        shallowRouting.reset('/event/errors?time=30d&project=project-1#latest');
        mocks.getJSON.mockImplementation(async (url: string) => {
            if (url === 'users/me') {
                return { data: { id: 'user-1' } };
            }

            return { data: url.endsWith('/saved-views/events') ? savedViews : [] };
        });
        mocks.patchJSON.mockImplementation(async (_url: string, changes: UpdateSavedView) => {
            const renamedView = { ...errorsView, ...changes } as SavedView;
            savedViews = [renamedView, otherView];
            return { data: renamedView };
        });
    });

    afterEach(async () => {
        cleanup();
        client.clear();
        organization.current = undefined;
        Object.assign(shallowRouting.navigating, { to: undefined });
        vi.clearAllMocks();
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    async function rename(name: string, slug: string): Promise<void> {
        await fireEvent.click(screen.getByRole('button', { name: 'View' }));
        await fireEvent.click(await screen.findByRole('menuitem', { name: 'Rename' }));
        await fireEvent.input(await screen.findByLabelText('Name'), { target: { value: name } });
        await fireEvent.input(screen.getByLabelText('URL name'), { target: { value: slug } });
        await fireEvent.click(screen.getByRole('button', { name: 'Rename' }));
    }

    it('follows the new URL with the visible filters and keeps the view ready', async () => {
        // Arrange
        let slugsWhenNavigating: (null | string | undefined)[] = [];
        shallowRouting.goto.mockImplementationOnce(async (href) => {
            slugsWhenNavigating = client.getQueryData<SavedView[]>(queryKeys.view('organization-1', 'events'))!.map((view) => view.slug);
            // Commit the route after the page has seen the renamed list, as a slower navigation does.
            await screen.findByText('View loading');
            shallowRouting.visit(href.toString());
        });
        render(SavedViewPickerTestHarness, { client });
        await screen.findByText('View ready');

        // Act
        await rename('Failures', 'failures');

        // Assert
        await vi.waitFor(() => expect(window.location.pathname).toBe('/event/failures'));
        expect(shallowRouting.goto).toHaveBeenCalledExactlyOnceWith('/event/failures?time=30d&project=project-1#latest', { replace: true });
        expect(slugsWhenNavigating).toEqual(['failures', 'other']);
        expect(await screen.findByText('View ready')).toBeTruthy();
        expect(mocks.toast.success).toHaveBeenCalledExactlyOnceWith('View renamed to "Failures".');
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
        render(SavedViewPickerTestHarness, { client });
        await screen.findByText('View ready');
        await rename('Failures', slug);

        // Act
        whileSaving();
        save.resolve({ data: { ...errorsView, name: 'Failures', slug } });

        // Assert
        await vi.waitFor(() => expect(mocks.toast.success).toHaveBeenCalledExactlyOnceWith('View renamed to "Failures".'));
        expect(shallowRouting.goto).not.toHaveBeenCalled();
    });

    it('offers the new URL instead of a second rename when the view was saved but navigation failed', async () => {
        // Arrange
        const href = '/event/failures?time=30d&project=project-1#latest';
        shallowRouting.goto.mockRejectedValueOnce(new Error('Failed to load the page'));
        render(SavedViewPickerTestHarness, { client });
        await screen.findByText('View ready');

        // Act
        await rename('Failures', 'failures');

        // Assert
        await vi.waitFor(() => expect(mocks.toast.error).toHaveBeenCalledOnce());
        expect(mocks.toast.success).toHaveBeenCalledExactlyOnceWith('View renamed to "Failures".');
        const [message, options] = mocks.toast.error.mock.calls[0]!;
        expect(message).toBe('The view was renamed, but its new URL could not be opened.');

        // Act
        options.action.onClick();

        // Assert
        expect(shallowRouting.goto).toHaveBeenCalledTimes(2);
        expect(shallowRouting.goto).toHaveBeenLastCalledWith(href, { replace: true });
    });
});
