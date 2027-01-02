import { type FetchClientResponse, type ProblemDetails, useFetchClient } from '@foundatiofx/fetchclient';
import { createMutation, createQuery, QueryClient, useQueryClient } from '@tanstack/svelte-query';
import { SvelteSet } from 'svelte/reactivity';

import type { WebSocketMessageValue } from '#features/websockets/models.ts';
import type { WorkInProgressResult } from '#shared/models/index.ts';

import { accessToken } from '#features/auth/index.svelte.ts';

import type { DuplicateStackGroup, MergeStacksRequest, Stack, StackGrouping, StackStatus } from './models';

export interface ProjectStackNotificationRefresher {
    cancel: () => void;
    schedule: (projectId?: string, refreshImmediately?: boolean) => void;
}

export function createProjectStackNotificationRefresher(queryClient: QueryClient): ProjectStackNotificationRefresher {
    const pendingProjectIds = new SvelteSet<string | undefined>();
    let trailingRefresh: ReturnType<typeof setTimeout> | undefined;
    const refresh = () => {
        const projectIds = [...pendingProjectIds];

        void queryClient.invalidateQueries({
            predicate: (query) =>
                isProjectStacksQueryKey(query.queryKey) && (projectIds.includes(undefined) || projectIds.includes(query.queryKey[2] as string)),
            queryKey: queryKeys.type,
            refetchType: 'active'
        });
    };

    return {
        cancel: () => {
            pendingProjectIds.clear();
            if (trailingRefresh !== undefined) {
                clearTimeout(trailingRefresh);
                trailingRefresh = undefined;
            }
        },
        schedule: (projectId?: string, refreshImmediately = true) => {
            pendingProjectIds.add(projectId);
            if (trailingRefresh !== undefined) {
                return;
            }

            if (refreshImmediately) {
                refresh();
            }

            trailingRefresh = setTimeout(() => {
                trailingRefresh = undefined;
                refresh();
                pendingProjectIds.clear();
            }, STACK_NOTIFICATION_THROTTLE_MS);
        }
    };
}

export async function invalidateStackQueries(queryClient: QueryClient, message: WebSocketMessageValue<'StackChanged'>) {
    const { id } = message;

    // Every event changes its stack, and finding similar stacks is a lot of work. They're read again when someone looks at them.
    await queryClient.invalidateQueries({
        queryKey: queryKeys.groupings,
        refetchType: 'none'
    });

    if (id) {
        await queryClient.invalidateQueries({
            queryKey: queryKeys.id(id)
        });
    } else {
        await queryClient.invalidateQueries({
            predicate: (query) => !isProjectStacksQueryKey(query.queryKey),
            queryKey: queryKeys.type
        });
    }
}

export const STACK_GROUPING_QUERY_STALE_TIME_MS = 5 * 60 * 1000;
export const STACK_LIST_QUERY_STALE_TIME_MS = 60 * 1000;
export const STACK_NOTIFICATION_THROTTLE_MS = 5 * 1000;

export const queryKeys = {
    deleteMarkCritical: (ids: string[] | undefined) => [...queryKeys.ids(ids), 'mark-not-critical'] as const,
    deleteNotDuplicates: () => [...queryKeys.groupings, 'delete-not-duplicates'] as const,
    deleteStack: (ids: string[] | undefined) => [...queryKeys.ids(ids), 'delete'] as const,
    duplicates: (organizationId: string | undefined, projectId?: string) => [...queryKeys.groupings, 'duplicates', organizationId, projectId] as const,
    // Not under the stack's own key: that one is invalidated by every event, and finding similar stacks is more work than reading one.
    grouping: (id: string | undefined) => [...queryKeys.groupings, id] as const,
    groupings: ['StackGrouping'] as const,
    id: (id: string | undefined) => [...queryKeys.type, id] as const,
    ids: (ids: string[] | undefined) => [...queryKeys.type, ...(ids ?? [])] as const,
    postAddLink: (id: string | undefined) => [...queryKeys.id(id), 'add-link'] as const,
    postChangeStatus: (ids: string[] | undefined) => [...queryKeys.ids(ids), 'change-status'] as const,
    postMarkCritical: (ids: string[] | undefined) => [...queryKeys.ids(ids), 'mark-critical'] as const,
    postMarkFixed: (ids: string[] | undefined) => [...queryKeys.ids(ids), 'mark-fixed'] as const,
    postMarkNotDuplicates: () => [...queryKeys.groupings, 'not-duplicates'] as const,
    postMarkSnoozed: (ids: string[] | undefined) => [...queryKeys.ids(ids), 'mark-snoozed'] as const,
    postMergeStacks: () => [...queryKeys.groupings, 'merge'] as const,
    postPromote: (ids: string[] | undefined) => [...queryKeys.ids(ids), 'promote'] as const,
    postRemoveLink: (id: string | undefined) => [...queryKeys.id(id), 'remove-link'] as const,
    postSeparateStack: () => [...queryKeys.groupings, 'separate'] as const,
    project: (projectId: string | undefined, params?: GetProjectStacksParams) =>
        [
            ...queryKeys.projects(projectId),
            {
                params
            }
        ] as const,
    projects: (projectId: string | undefined) => [...queryKeys.type, 'project', projectId] as const,
    type: ['Stack'] as const
};

export interface DeleteStackRequest {
    route: {
        ids: string[] | undefined;
    };
}

export interface GetDuplicateStacksRequest {
    enabled?: () => boolean;
    /** Only compares the stacks of this project, so a busy one doesn't crowd it out. */
    params?: {
        project_id?: string;
    };
    route: {
        organizationId: string | undefined;
    };
}

export interface GetProjectStacksParams {
    filter?: string;
    limit?: number;
    page?: number;
    sort?: string;
}

export interface GetProjectStacksRequest {
    params?: GetProjectStacksParams;
    route: {
        projectId: string | undefined;
    };
}

export interface GetStackRequest {
    route: {
        id: string | undefined;
    };
}

export interface NotDuplicatesParams {
    id: string;
    stackIds: string[];
}

export interface PostAddLinkRequest {
    route: {
        id: string | undefined;
    };
}

export interface PostChangeStatusRequest {
    route: {
        ids: string[] | undefined;
    };
}

export interface PostMarkCriticalRequest {
    route: {
        ids: string[] | undefined;
    };
}

export interface PostMarkFixedRequest {
    route: {
        ids: string[] | undefined;
    };
}

export interface PostMarkSnoozedRequest {
    route: {
        ids: string[] | undefined;
    };
}

export interface PostMergeStacksParams extends MergeStacksRequest {
    id: string;
}

export interface PostPromoteRequest {
    route: {
        ids: string[] | undefined;
    };
}

export interface PostRemoveLinkRequest {
    route: {
        id: string | undefined;
    };
}

export interface PostSeparateStackParams {
    id: string;
    stackId: string;
}

export function deleteMarkCritical(request: PostMarkCriticalRequest) {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.ids?.length,
        mutationFn: async () => {
            const client = useFetchClient();
            await client.delete(`stacks/${request.route.ids?.join(',')}/mark-critical`);
        },
        mutationKey: queryKeys.deleteMarkCritical(request.route.ids),
        onError: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        },
        onSuccess: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        }
    }));
}

export function deleteNotDuplicates() {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, NotDuplicatesParams>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async ({ id, stackIds }) => {
            const client = useFetchClient();
            await client.delete(`stacks/${id}/not-duplicates/${stackIds.join(',')}`);
        },
        mutationKey: queryKeys.deleteNotDuplicates(),
        onSettled: () =>
            queryClient.invalidateQueries({
                queryKey: queryKeys.groupings
            })
    }));
}

export function deleteStack(request: DeleteStackRequest) {
    const queryClient = useQueryClient();
    return createMutation<WorkInProgressResult, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.ids?.length,
        mutationFn: async () => {
            const client = useFetchClient();
            const response = await client.deleteJSON<WorkInProgressResult>(`stacks/${request.route.ids?.join(',')}`);

            return response.data!;
        },
        mutationKey: queryKeys.deleteStack(request.route.ids),
        onError: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        },
        onSuccess: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        }
    }));
}

export function getDuplicateStacksQuery(request: GetDuplicateStacksRequest) {
    return createQuery<DuplicateStackGroup[], ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.organizationId && (request.enabled?.() ?? true),
        queryFn: async () => {
            const client = useFetchClient();
            const response = await client.getJSON<DuplicateStackGroup[]>(`organizations/${request.route.organizationId}/duplicate-stacks`, {
                params: {
                    projectId: request.params?.project_id
                }
            });

            return response.data!;
        },
        queryKey: queryKeys.duplicates(request.route.organizationId, request.params?.project_id),
        staleTime: STACK_GROUPING_QUERY_STALE_TIME_MS
    }));
}

// Cacheable reads intentionally finish after their observer unmounts so navigation can reuse the result instead of aborting and restarting the request.
export function getProjectStacksQuery(request: GetProjectStacksRequest) {
    const queryClient = useQueryClient();

    return createQuery<FetchClientResponse<Stack[]>, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.projectId,
        onSuccess: (data: FetchClientResponse<Stack[]>) => {
            data.data?.forEach((stack) => {
                queryClient.setQueryData(queryKeys.id(stack.id!), stack);
            });
        },
        queryClient,
        queryFn: async () => {
            const client = useFetchClient();
            const response = await client.getJSON<Stack[]>(`projects/${request.route.projectId}/stacks`, {
                params: request.params as Record<string, unknown>
            });

            return response;
        },
        queryKey: queryKeys.project(request.route.projectId, request.params),
        staleTime: STACK_LIST_QUERY_STALE_TIME_MS
    }));
}

export function getStackGroupingQuery(request: GetStackRequest) {
    return createQuery<StackGrouping, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        queryFn: async () => {
            const client = useFetchClient();
            const response = await client.getJSON<StackGrouping>(`stacks/${request.route.id}/grouping`);

            return response.data!;
        },
        queryKey: queryKeys.grouping(request.route.id),
        staleTime: STACK_GROUPING_QUERY_STALE_TIME_MS
    }));
}

export function getStackQuery(request: GetStackRequest) {
    return createQuery<Stack, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        queryFn: async () => {
            const client = useFetchClient();
            const response = await client.getJSON<Stack>(`stacks/${request.route.id}`);

            return response.data!;
        },
        queryKey: queryKeys.id(request.route.id)
    }));
}

export function postAddLink(request: PostAddLinkRequest) {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, string>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (url: string) => {
            const client = useFetchClient();
            await client.post(`stacks/${request.route.id}/add-link`, {
                value: url
            });
        },
        mutationKey: queryKeys.postAddLink(request.route.id),
        onError: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        },
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        }
    }));
}

export function postChangeStatus(request: PostChangeStatusRequest) {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, StackStatus>(() => ({
        enabled: () => !!accessToken.current && !!request.route.ids?.length,
        mutationFn: async (status: StackStatus) => {
            const client = useFetchClient();
            await client.post(`stacks/${request.route.ids?.join(',')}/change-status`, undefined, {
                params: {
                    status
                }
            });
        },
        mutationKey: queryKeys.postChangeStatus(request.route.ids),
        onError: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        },
        onSuccess: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        }
    }));
}

export function postMarkCritical(request: PostMarkCriticalRequest) {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.ids?.length,
        mutationFn: async () => {
            const client = useFetchClient();
            await client.post(`stacks/${request.route.ids?.join(',')}/mark-critical`);
        },
        mutationKey: queryKeys.postMarkCritical(request.route.ids),
        onError: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        },
        onSuccess: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        }
    }));
}

export function postMarkFixed(request: PostMarkFixedRequest) {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, string | undefined>(() => ({
        enabled: () => !!accessToken.current && !!request.route.ids?.length,
        mutationFn: async (version?: string) => {
            const client = useFetchClient();
            await client.post(`stacks/${request.route.ids?.join(',')}/mark-fixed`, undefined, {
                params: {
                    version
                }
            });
        },
        mutationKey: queryKeys.postMarkFixed(request.route.ids),
        onError: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        },
        onSuccess: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        }
    }));
}

export function postMarkNotDuplicates() {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, NotDuplicatesParams>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async ({ id, stackIds }) => {
            const client = useFetchClient();
            await client.post(`stacks/${id}/not-duplicates`, {
                stack_ids: stackIds
            });
        },
        mutationKey: queryKeys.postMarkNotDuplicates(),
        onSettled: () =>
            queryClient.invalidateQueries({
                queryKey: queryKeys.groupings
            })
    }));
}

export function postMarkSnoozed(request: PostMarkSnoozedRequest) {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, Date>(() => ({
        enabled: () => !!accessToken.current && !!request.route.ids?.length,
        mutationFn: async (snoozeUntilUtc: Date) => {
            const client = useFetchClient();
            await client.post(`stacks/${request.route.ids?.join(',')}/mark-snoozed`, undefined, {
                params: {
                    snoozeUntilUtc: snoozeUntilUtc.toISOString()
                }
            });
        },
        mutationKey: queryKeys.postMarkSnoozed(request.route.ids),
        onError: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        },
        onSuccess: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        }
    }));
}

export function postMergeStacks() {
    const queryClient = useQueryClient();
    return createMutation<Stack, ProblemDetails, PostMergeStacksParams>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async ({ id, ...body }) => {
            const client = useFetchClient();
            const response = await client.postJSON<Stack>(`stacks/${id}/merge`, body);

            return response.data!;
        },
        mutationKey: queryKeys.postMergeStacks(),
        onSettled: () => invalidateStackGrouping(queryClient)
    }));
}

export function postPromote(request: PostPromoteRequest) {
    const queryClient = useQueryClient();
    return createMutation<FetchClientResponse<unknown>, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.ids?.length,
        mutationFn: async () => {
            const client = useFetchClient();
            const response = await client.post(`stacks/${request.route.ids?.join(',')}/promote`, undefined, {
                expectedStatusCodes: [200, 404, 426, 501]
            });

            return response;
        },
        mutationKey: queryKeys.postPromote(request.route.ids),
        onError: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        },
        onSuccess: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        }
    }));
}

export function postRemoveLink(request: PostRemoveLinkRequest) {
    const queryClient = useQueryClient();
    return createMutation<void, ProblemDetails, string>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (url: string) => {
            const client = useFetchClient();
            await client.post(`stacks/${request.route.id}/remove-link`, {
                value: url
            });
        },
        mutationKey: queryKeys.postRemoveLink(request.route.id),
        onError: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        },
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        }
    }));
}

export function postSeparateStack() {
    const queryClient = useQueryClient();
    return createMutation<Stack, ProblemDetails, PostSeparateStackParams>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async ({ id, stackId }) => {
            const client = useFetchClient();
            const response = await client.postJSON<Stack>(`stacks/${id}/separate`, {
                stack_id: stackId
            });

            return response.data!;
        },
        mutationKey: queryKeys.postSeparateStack(),
        onSettled: () => invalidateStackGrouping(queryClient)
    }));
}

export async function prefetchStack(request: GetStackRequest) {
    if (!accessToken.current) {
        return;
    }

    const queryClient = useQueryClient();
    await queryClient.prefetchQuery<Stack, ProblemDetails>({
        queryFn: async () => {
            const client = useFetchClient();
            const response = await client.getJSON<Stack>(`stacks/${request.route.id}`);

            return response.data!;
        },
        queryKey: queryKeys.id(request.route.id)
    });
}

/** Merging and separating change which stacks exist, so every list and the stacks themselves are read again. */
async function invalidateStackGrouping(queryClient: QueryClient): Promise<void> {
    await Promise.all([
        queryClient.invalidateQueries({
            queryKey: queryKeys.groupings
        }),
        queryClient.invalidateQueries({
            queryKey: queryKeys.type
        })
    ]);
}

function isProjectStacksQueryKey(queryKey: readonly unknown[]): boolean {
    return queryKey[0] === queryKeys.type[0] && queryKey[1] === 'project';
}
