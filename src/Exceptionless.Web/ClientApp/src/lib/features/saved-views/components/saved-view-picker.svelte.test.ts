import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import * as Tooltip from '#comp/ui/tooltip/index.ts';

import type { SavedView } from '../models';

const mocks = vi.hoisted(() => ({
    goto: vi.fn(),
    toast: { error: vi.fn(), success: vi.fn() },
    update: vi.fn()
}));

vi.mock('$app/navigation', () => ({ goto: mocks.goto }));
vi.mock('$app/paths', () => ({ resolve: (route: string) => route.replace('/(app)', '') }));
vi.mock('#features/navigation/visible-url.ts', () => ({
    getVisibleUrl: () => new URL('https://example.test/stack/old?time=last-7d#results')
}));
vi.mock('#features/organizations/context.svelte.ts', () => ({ organization: { current: 'organization-id' } }));
vi.mock('#features/organizations/api.svelte.ts', () => ({
    getOrganizationQuery: () => ({}),
    getOrganizationsQuery: () => ({})
}));
vi.mock('#features/users/api.svelte.ts', () => ({ getMeQuery: () => ({}) }));
vi.mock('#features/product-tours/components/saved-view-create-tour.svelte', () => ({ default: () => ({}) }));
vi.mock('../api.svelte', () => ({
    deleteSavedView: () => ({}),
    markSavedViewDeleted: vi.fn(),
    patchSavedView: () => ({ mutateAsync: mocks.update }),
    postSavedView: () => ({}),
    putOrganizationSavedViewDefault: () => ({}),
    putUserSavedViewDefault: () => ({}),
    restoreDeletedSavedView: vi.fn()
}));
vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));

import SavedViewPicker from './saved-view-picker.svelte';

const view: SavedView = {
    created_by_user_id: 'user-id',
    created_utc: '2026-01-01T00:00:00Z',
    id: 'view-id',
    name: 'Old',
    organization_id: 'organization-id',
    slug: 'old',
    updated_utc: '2026-01-01T00:00:00Z',
    version: 1,
    view_type: 'stacks'
};

describe('Saved view picker', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        mocks.update.mockResolvedValue({ ...view, name: 'Renamed', slug: 'renamed' });
        mocks.goto.mockRejectedValueOnce(new Error('navigation failed')).mockResolvedValue(undefined);
    });

    afterEach(cleanup);

    it('retries navigation without renaming a second time when the save already succeeded', async () => {
        render(
            SavedViewPicker,
            {
                props: {
                    activeSavedView: view,
                    autoFillColumnId: null,
                    filters: [],
                    isModified: false,
                    onClearSavedView: vi.fn(),
                    onLoadView: vi.fn(),
                    onResetToSaved: vi.fn(),
                    onSavedViewUpdated: vi.fn(),
                    savedViews: [view],
                    setAutoFillColumnId: vi.fn(),
                    setWrappedColumnIds: vi.fn(),
                    table: { getAllLeafColumns: () => [] } as never,
                    view: 'stacks',
                    wrappedColumnIds: []
                }
            },
            { wrapper: Tooltip.Provider }
        );
        await fireEvent.click(screen.getByRole('button', { name: 'View' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: 'Rename' }));
        await fireEvent.input(screen.getByLabelText('Name'), { target: { value: 'Renamed' } });
        await fireEvent.click(screen.getByRole('button', { name: 'Rename' }));

        await waitFor(() => expect(mocks.toast.error).toHaveBeenCalledOnce());
        expect(mocks.update).toHaveBeenCalledExactlyOnceWith({ name: 'Renamed', slug: 'renamed' });
        expect(mocks.goto).toHaveBeenCalledExactlyOnceWith('/stack/renamed?time=last-7d#results', { replaceState: true });
        expect(screen.queryByRole('dialog', { name: 'Rename View' })).not.toBeInTheDocument();
        expect(mocks.toast.error).toHaveBeenCalledWith(expect.stringContaining('renamed'), {
            action: { label: 'Open renamed view', onClick: expect.any(Function) }
        });
        const [, options] = mocks.toast.error.mock.calls[0] as [string, { action: { onClick: () => Promise<void> } }];
        await options.action.onClick();
        expect(mocks.update).toHaveBeenCalledTimes(1);
        expect(mocks.goto).toHaveBeenCalledTimes(2);
        expect(mocks.goto).toHaveBeenLastCalledWith('/stack/renamed?time=last-7d#results', { replaceState: true });
    });
});
