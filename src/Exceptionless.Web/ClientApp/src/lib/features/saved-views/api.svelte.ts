import { type ProblemDetails, useFetchClient } from '@foundatiofx/fetchclient';
import { createMutation, createQuery, type QueryClient, useQueryClient } from '@tanstack/svelte-query';

import type { WorkInProgressResult } from '#features/shared/models/index.ts';
import type { WebSocketMessageValue } from '#features/websockets/models.ts';

import { accessToken } from '#features/auth/index.svelte.ts';
import { setOrganizationDefaultSavedView } from '#features/organizations/api.svelte.ts';
import { setCurrentUserSavedViewDefault, setCurrentUserSavedViewOrder } from '#features/users/api.svelte.ts';
import { ChangeType } from '#features/websockets/models.ts';

import type { NewSavedView, SavedView, UpdateSavedView, UpdateSavedViewDefault, UpdateSavedViewOrder } from './models';

export const SAVED_VIEW_REFRESH_DELAY_MS = 1500;
export const SAVED_VIEW_QUERY_STALE_TIME_MS = 60 * 1000;
const SAVED_VIEW_PAGE_SIZE = 100;

const savedViewInvalidationTimers = new WeakMap<QueryClient, Record<string, ReturnType<typeof setTimeout>>>();

export async function invalidateSavedViewQueries(queryClient: QueryClient, message: WebSocketMessageValue<'SavedViewChanged'>) {
    const { change_type, id, organization_id } = message;

    // Removals: evict from cache immediately without a refetch.
    if (change_type === ChangeType.Removed) {
        if (id && !removedSavedViewIds.includes(id)) {
            removedSavedViewIds = [...removedSavedViewIds, id];
        }

        if (id && organization_id) {
            const cached = queryClient.getQueryData<SavedView[]>(queryKeys.organization(organization_id));
            const savedView = cached?.find((v) => v.id === id);
            if (savedView) {
                removeSavedViewFromCaches(queryClient, savedView, organization_id);
                return;
            }
        }

        await invalidateSavedViewCache(queryClient, organization_id);
        return;
    }

    // Added/Saved websocket events can arrive before Elasticsearch refresh exposes the
    // saved view to list queries. Mutations already seed the cache, so keep that optimistic
    // item visible and coalesce refetches until the refresh window after the latest event.
    if (change_type === ChangeType.Added || change_type === ChangeType.Saved) {
        scheduleSavedViewInvalidation(queryClient, organization_id);
        return;
    }

    cancelScheduledSavedViewInvalidation(queryClient, organization_id);
    await invalidateSavedViewCache(queryClient, organization_id);
}

function cancelScheduledSavedViewInvalidation(queryClient: QueryClient, organizationId: string | undefined) {
    const timers = savedViewInvalidationTimers.get(queryClient);
    const key = organizationId ?? '';
    const timer = timers?.[key];
    if (timers && timer !== undefined) {
        clearTimeout(timer);
        delete timers[key];
    }
}

// Saved views are opened by slug from this list, so a view on a page that never loads would look like it does not exist.
async function getAllSavedViews(path: string): Promise<SavedView[]> {
    const client = useFetchClient();
    const savedViews: SavedView[] = [];
    let hasNextPage = true;

    for (let page = 1; hasNextPage; page++) {
        const response = await client.getJSON<SavedView[]>(path, {
            params: {
                limit: SAVED_VIEW_PAGE_SIZE,
                page
            }
        });
        savedViews.push(...response.data!);
        hasNextPage = !!response.meta.links.next;
    }

    return savedViews;
}

async function invalidateSavedViewCache(queryClient: QueryClient, organizationId: string | undefined) {
    if (organizationId) {
        await queryClient.invalidateQueries({
            queryKey: queryKeys.organization(organizationId)
        });
    } else {
        await queryClient.invalidateQueries({
            queryKey: queryKeys.type
        });
    }
}

function scheduleSavedViewInvalidation(queryClient: QueryClient, organizationId: string | undefined) {
    cancelScheduledSavedViewInvalidation(queryClient, organizationId);

    const timers = savedViewInvalidationTimers.get(queryClient) ?? {};
    savedViewInvalidationTimers.set(queryClient, timers);

    const key = organizationId ?? '';
    timers[key] = setTimeout(() => {
        delete timers[key];
        void invalidateSavedViewCache(queryClient, organizationId);
    }, SAVED_VIEW_REFRESH_DELAY_MS);
}

export const queryKeys = {
    id: (id: string | undefined) => [...queryKeys.type, id] as const,
    organization: (organizationId: string | undefined) => [...queryKeys.type, 'organization', organizationId] as const,
    predefined: (organizationId: string | undefined) => [...queryKeys.type, 'organization', organizationId, 'predefined'] as const,
    type: ['SavedView'] as const,
    view: (organizationId: string | undefined, view: string | undefined) => [...queryKeys.type, 'organization', organizationId, 'view', view] as const
};

let deletedSavedViewIds = $state<string[]>([]);
// Views the server reported as removed, wherever that happened. A view missing from a list may only be on another page.
let removedSavedViewIds = $state<string[]>([]);

type UpdateUserSavedViewOrder = UpdateSavedViewOrder & {
    view_type: string;
};

export function deletePredefinedSavedView(request: { route: { id: string | undefined } }) {
    return createMutation<void, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async () => {
            const client = useFetchClient();
            await client.delete(`saved-views/${request.route.id}/predefined`, {
                expectedStatusCodes: [204]
            });
        }
    }));
}

export function deleteSavedView(request: { route: { organizationId: string | undefined } }) {
    const queryClient = useQueryClient();

    return createMutation<WorkInProgressResult, ProblemDetails, SavedView>(() => ({
        enabled: () => !!accessToken.current && !!request.route.organizationId,
        mutationFn: async (savedView: SavedView) => {
            const client = useFetchClient();
            const response = await client.deleteJSON<WorkInProgressResult>(`saved-views/${savedView.id}`);
            return response.data!;
        },
        onError: (_error: ProblemDetails, savedView: SavedView) => {
            restoreDeletedSavedView(savedView);
            syncSavedViewCaches(queryClient, savedView, request.route.organizationId);
        },
        onMutate: (savedView: SavedView) => {
            markSavedViewDeleted(savedView);
            removeSavedViewFromCaches(queryClient, savedView, request.route.organizationId);
        },
        onSettled: () => {
            void queryClient.invalidateQueries({
                queryKey: queryKeys.type
            });
        },
        onSuccess: (_data: WorkInProgressResult, savedView: SavedView) => {
            removeSavedViewFromCaches(queryClient, savedView, request.route.organizationId);
        }
    }));
}

// Cacheable reads intentionally finish after their observer unmounts so navigation can reuse the result instead of aborting and restarting the request.
export function getSavedViewsByViewQuery(request: { route: { organizationId: string | undefined; view: string | undefined } }) {
    return createQuery<SavedView[], ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.organizationId && !!request.route.view,
        queryFn: () => getAllSavedViews(`organizations/${request.route.organizationId}/saved-views/${request.route.view}`),
        queryKey: queryKeys.view(request.route.organizationId, request.route.view),
        staleTime: SAVED_VIEW_QUERY_STALE_TIME_MS
    }));
}

export function getSavedViewsQuery(request: { route: { organizationId: string | undefined } }) {
    return createQuery<SavedView[], ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.organizationId,
        queryFn: () => getAllSavedViews(`organizations/${request.route.organizationId}/saved-views`),
        queryKey: queryKeys.organization(request.route.organizationId),
        staleTime: SAVED_VIEW_QUERY_STALE_TIME_MS
    }));
}

export function isSavedViewDeleted(savedView: SavedView): boolean {
    return !!savedView.id && deletedSavedViewIds.includes(savedView.id);
}

export function isSavedViewRemoved(id: string): boolean {
    return removedSavedViewIds.includes(id);
}

export function markSavedViewDeleted(savedView: SavedView): void {
    if (savedView.id && !deletedSavedViewIds.includes(savedView.id)) {
        deletedSavedViewIds = [...deletedSavedViewIds, savedView.id];
    }
}

export function patchSavedView(request: { route: { id: string | undefined } }) {
    const queryClient = useQueryClient();

    return createMutation<SavedView, ProblemDetails, UpdateSavedView>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (data: UpdateSavedView) => {
            const client = useFetchClient();
            const response = await client.patchJSON<SavedView>(`saved-views/${request.route.id}`, data);
            return response.data!;
        },
        onSuccess: (savedView: SavedView) => {
            syncSavedViewCaches(queryClient, savedView);
        }
    }));
}

export function postPredefinedSavedView(request: { route: { id: string | undefined } }) {
    return createMutation<SavedView, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async () => {
            const client = useFetchClient();
            const response = await client.postJSON<SavedView>(`saved-views/${request.route.id}/predefined`, {});
            return response.data!;
        }
    }));
}

export function postPredefinedSavedViews(request: { route: { organizationId: string | undefined } }) {
    const queryClient = useQueryClient();

    return createMutation<SavedView[], ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.organizationId,
        mutationFn: async () => {
            const client = useFetchClient();
            const response = await client.postJSON<SavedView[]>(`organizations/${request.route.organizationId}/saved-views/predefined`, {});
            return response.data!;
        },
        mutationKey: queryKeys.predefined(request.route.organizationId),
        onSuccess: (savedViews: SavedView[]) => {
            for (const savedView of savedViews) {
                restoreDeletedSavedView(savedView);
                syncSavedViewCaches(queryClient, savedView, request.route.organizationId);
            }

            void queryClient.invalidateQueries({
                queryKey: queryKeys.organization(request.route.organizationId)
            });
            const viewTypes = savedViews.map((savedView) => savedView.view_type).filter((view, index, views) => views.indexOf(view) === index);
            for (const view of viewTypes) {
                void queryClient.invalidateQueries({
                    queryKey: queryKeys.view(request.route.organizationId, view)
                });
            }
        }
    }));
}

export function postSavedView(request: { route: { organizationId: string | undefined } }) {
    const queryClient = useQueryClient();

    return createMutation<SavedView, ProblemDetails, NewSavedView>(() => ({
        enabled: () => !!accessToken.current && !!request.route.organizationId,
        mutationFn: async (data: NewSavedView) => {
            const client = useFetchClient();
            const response = await client.postJSON<SavedView>(`organizations/${request.route.organizationId}/saved-views`, data);
            return response.data!;
        },
        onSuccess: (savedView: SavedView) => {
            syncSavedViewCaches(queryClient, savedView, request.route.organizationId);
        }
    }));
}

export function putOrganizationSavedViewDefault(request: { route: { organizationId: string | undefined } }) {
    return putSavedViewDefault(request, 'organization');
}

export function putUserSavedViewDefault(request: { route: { organizationId: string | undefined } }) {
    return putSavedViewDefault(request, 'user');
}

export function putUserSavedViewOrder(request: { route: { organizationId: string | undefined } }) {
    const queryClient = useQueryClient();

    return createMutation<{ order: UpdateSavedViewOrder; organizationId: string | undefined }, ProblemDetails, UpdateUserSavedViewOrder>(() => ({
        enabled: () => !!accessToken.current && !!request.route.organizationId,
        mutationFn: async ({ saved_view_ids, view_type }: UpdateUserSavedViewOrder) => {
            const client = useFetchClient();
            const organizationId = request.route.organizationId;
            const response = await client.putJSON<UpdateSavedViewOrder>(`organizations/${organizationId}/saved-view-order/${view_type}`, {
                saved_view_ids
            });
            return {
                order: response.data!,
                organizationId
            };
        },
        onSuccess: ({ order, organizationId }, variables: UpdateUserSavedViewOrder) => {
            if (organizationId) {
                setCurrentUserSavedViewOrder(queryClient, organizationId, variables.view_type, order.saved_view_ids);
            }
        }
    }));
}

export function removeSavedViewFromCaches(queryClient: QueryClient, savedView: SavedView, organizationId: string | undefined = savedView.organization_id) {
    const evict = (cachedViews: SavedView[] | undefined) => cachedViews?.filter((v) => v.id !== savedView.id);
    queryClient.setQueryData(queryKeys.view(organizationId, savedView.view_type), evict);
    queryClient.setQueryData(queryKeys.organization(organizationId), evict);
    queryClient.setQueriesData<SavedView[]>(
        {
            predicate: (query) =>
                query.queryKey[0] === queryKeys.type[0] &&
                query.queryKey[1] === 'organization' &&
                query.queryKey[2] === organizationId &&
                query.queryKey[3] === 'view'
        },
        evict
    );
}

export function restoreDeletedSavedView(savedView: SavedView): void {
    if (savedView.id) {
        deletedSavedViewIds = deletedSavedViewIds.filter((id) => id !== savedView.id);
    }
}

export function syncSavedViewCaches(queryClient: QueryClient, savedView: SavedView, organizationId: string | undefined = savedView.organization_id) {
    queryClient.setQueryData(queryKeys.view(organizationId, savedView.view_type), (cachedViews: SavedView[] | undefined) =>
        upsertSavedViewCache(cachedViews, savedView)
    );
    queryClient.setQueryData(queryKeys.organization(organizationId), (cachedViews: SavedView[] | undefined) => upsertSavedViewCache(cachedViews, savedView));
}

export function upsertSavedViewCache(cachedViews: SavedView[] | undefined, savedView: SavedView): SavedView[] {
    const views = cachedViews ?? [];
    const savedViewIndex = views.findIndex((view) => view.id === savedView.id);

    if (savedViewIndex === -1) {
        return [...views, savedView];
    }

    return views.map((view) => (view.id === savedView.id ? savedView : view));
}

function putSavedViewDefault(request: { route: { organizationId: string | undefined } }, scope: 'organization' | 'user') {
    const queryClient = useQueryClient();

    return createMutation<{ default: UpdateSavedViewDefault; organizationId: string | undefined }, ProblemDetails, UpdateSavedViewDefault>(() => ({
        enabled: () => !!accessToken.current && !!request.route.organizationId,
        mutationFn: async (data: UpdateSavedViewDefault) => {
            const client = useFetchClient();
            const organizationId = request.route.organizationId;
            const response = await client.putJSON<UpdateSavedViewDefault>(`organizations/${organizationId}/saved-view-defaults/${scope}`, data);
            return {
                default: response.data!,
                organizationId
            };
        },
        onSuccess: ({ default: savedViewDefault, organizationId }) => {
            if (!organizationId) {
                return;
            }

            if (scope === 'user') {
                setCurrentUserSavedViewDefault(queryClient, organizationId, savedViewDefault.saved_view_id ?? null);
            } else {
                setOrganizationDefaultSavedView(queryClient, organizationId, savedViewDefault.saved_view_id ?? null);
            }
        }
    }));
}
