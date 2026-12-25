import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { SavedView, UpdateSavedViewOrder } from './models';

const fetchClientMocks = vi.hoisted(() => ({ getJSON: vi.fn(), putJSON: vi.fn() }));
const queryClient = vi.hoisted(() => ({}));
const setCurrentUserSavedViewOrder = vi.hoisted(() => vi.fn());

vi.mock('#features/auth/index.svelte.ts', () => ({ accessToken: { current: 'access-token' } }));
vi.mock('#features/organizations/api.svelte.ts', () => ({ setOrganizationDefaultSavedView: vi.fn() }));
vi.mock('#features/users/api.svelte.ts', () => ({
    setCurrentUserSavedViewDefault: vi.fn(),
    setCurrentUserSavedViewOrder
}));
vi.mock('@foundatiofx/fetchclient', () => ({
    useFetchClient: () => fetchClientMocks
}));
vi.mock('@tanstack/svelte-query', () => ({
    createMutation: (options: () => unknown) => options(),
    createQuery: (options: () => unknown) => options(),
    useQueryClient: () => queryClient
}));

import { getSavedViewsByViewQuery, getSavedViewsQuery, putUserSavedViewOrder } from './api.svelte';

type SavedViewOrderMutationOptions = {
    mutationFn: (variables: UpdateSavedViewOrder & { view_type: string }) => Promise<{
        order: UpdateSavedViewOrder;
        organizationId: string | undefined;
    }>;
    onSuccess: (data: { order: UpdateSavedViewOrder; organizationId: string | undefined }, variables: UpdateSavedViewOrder & { view_type: string }) => void;
};

describe('saved view lists', () => {
    beforeEach(() => {
        vi.clearAllMocks();
    });

    it.each([
        {
            name: 'every view in the organization',
            path: 'organizations/organization-a/saved-views',
            query: () => getSavedViewsQuery({ route: { organizationId: 'organization-a' } })
        },
        {
            name: 'every view for one dashboard',
            path: 'organizations/organization-a/saved-views/events',
            query: () => getSavedViewsByViewQuery({ route: { organizationId: 'organization-a', view: 'events' } })
        }
    ])('loads $name when they span more than one API page', async ({ path, query }) => {
        // Arrange
        const firstPage = [{ id: 'view-1' }, { id: 'view-2' }];
        const secondPage = [{ id: 'view-3' }];
        fetchClientMocks.getJSON
            .mockResolvedValueOnce({ data: firstPage, meta: { links: { next: { page: '2', rel: 'next' } } } })
            .mockResolvedValueOnce({ data: secondPage, meta: { links: { previous: { page: '1', rel: 'previous' } } } });
        const { queryFn } = query() as unknown as { queryFn: () => Promise<SavedView[]> };

        // Act
        const savedViews = await queryFn();

        // Assert
        expect(savedViews).toEqual([...firstPage, ...secondPage]);
        expect(fetchClientMocks.getJSON.mock.calls).toEqual([
            [path, { params: { limit: 100, page: 1 } }],
            [path, { params: { limit: 100, page: 2 } }]
        ]);
    });
});

describe('putUserSavedViewOrder', () => {
    beforeEach(() => {
        vi.clearAllMocks();
    });

    it('updates the cache for the organization that originated the request', async () => {
        const route = { organizationId: 'organization-a' as string | undefined };
        const variables = { saved_view_ids: ['saved-view-id'], view_type: 'events' };
        fetchClientMocks.putJSON.mockResolvedValue({ data: { saved_view_ids: variables.saved_view_ids } });
        const mutation = putUserSavedViewOrder({ route }) as unknown as SavedViewOrderMutationOptions;

        const resultPromise = mutation.mutationFn(variables);
        route.organizationId = 'organization-b';
        const result = await resultPromise;
        mutation.onSuccess(result, variables);

        expect(fetchClientMocks.putJSON).toHaveBeenCalledWith('organizations/organization-a/saved-view-order/events', {
            saved_view_ids: variables.saved_view_ids
        });
        expect(setCurrentUserSavedViewOrder).toHaveBeenCalledWith(queryClient, 'organization-a', 'events', variables.saved_view_ids);
    });
});
