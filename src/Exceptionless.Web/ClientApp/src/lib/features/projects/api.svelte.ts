import { type FetchClientResponse, type ProblemDetails, useFetchClient } from '@foundatiofx/fetchclient';
import { createMutation, createQuery, QueryClient, useQueryClient } from '@tanstack/svelte-query';

import type {
    ClientConfiguration,
    NewProject,
    NewProjectEnvironment,
    NotificationSettings,
    ProjectDiscardedEnvironments,
    ProjectEnvironmentSettings,
    ProjectStackingSettings,
    SourceMapArtifact,
    StackingPreview,
    TestStackingRules,
    UpdateProject,
    UpdateProjectEnvironment,
    UpdateProjectEnvironmentSettings,
    UpdateProjectStackingSettings,
    ViewProject
} from '#features/projects/models.ts';
import type { StringValueFromBody, WorkInProgressResult } from '#features/shared/models/index.ts';
import type { WebSocketMessageValue } from '#features/websockets/models.ts';

import { accessToken } from '#features/auth/index.svelte.ts';
import { queryKeys as eventQueryKeys } from '#features/events/api.svelte.ts';
import { fetchApiJson } from '#features/shared/api/api.svelte.ts';
import { queryKeys as stackQueryKeys } from '#features/stacks/api.svelte.ts';
import { invalidateTaskQueries } from '#features/tasks/api.svelte.ts';

export async function invalidateProjectQueries(queryClient: QueryClient, message: WebSocketMessageValue<'ProjectChanged'>) {
    const { id, organization_id } = message;
    if (id) {
        await queryClient.invalidateQueries({
            queryKey: queryKeys.id(id)
        });
    }

    if (organization_id) {
        await queryClient.invalidateQueries({
            queryKey: queryKeys.organization(organization_id)
        });
    }

    if (!id && !organization_id) {
        await queryClient.invalidateQueries({
            queryKey: queryKeys.type
        });
    } else {
        await queryClient.invalidateQueries({
            queryKey: queryKeys.projects()
        });
    }

    await invalidateProjectSummaryQueries(queryClient);
}

export async function invalidateProjectSummaryQueries(queryClient: QueryClient): Promise<void> {
    await Promise.all([
        queryClient.invalidateQueries({
            queryKey: eventQueryKeys.type
        }),
        queryClient.invalidateQueries({
            queryKey: stackQueryKeys.type
        })
    ]);
}

// TODO: Do we need to scope these all by organization?
export const queryKeys = {
    addEnvironment: (id: string | undefined) => [...queryKeys.id(id), 'add-environment'] as const,
    config: (id: string | undefined) => [...queryKeys.id(id), 'config'] as const,
    deleteConfig: (id: string | undefined) => [...queryKeys.id(id), 'delete-config'] as const,
    deleteData: (id: string | undefined) => [...queryKeys.id(id), 'delete-data'] as const,
    deleteProject: (ids: string[] | undefined) => [...queryKeys.ids(ids), 'delete'] as const,
    deletePromotedTab: (id: string | undefined) => [...queryKeys.id(id), 'demote-tab'] as const,
    deleteSlack: (id: string | undefined) => [...queryKeys.id(id), 'delete-slack'] as const,
    discardedEnvironments: (id: string | undefined) => [...queryKeys.id(id), 'discarded-environments'] as const,
    generateSampleData: (id: string | undefined) => [...queryKeys.id(id), 'sample-data'] as const,
    id: (id: string | undefined) => [...queryKeys.type, id] as const,
    ids: (ids: string[] | undefined) => [...queryKeys.type, ...(ids ?? [])] as const,
    integrationNotificationSettings: (id: string | undefined, integration: string) => [...queryKeys.id(id), integration, 'notification-settings'] as const,
    organization: (id: string | undefined) => [...queryKeys.type, 'organization', id] as const,
    postConfig: (id: string | undefined) => [...queryKeys.id(id), 'post-config'] as const,
    postData: (id: string | undefined) => [...queryKeys.id(id), 'post-data'] as const,
    postProject: () => [...queryKeys.type, 'post-project'] as const,
    postPromotedTab: (id: string | undefined) => [...queryKeys.id(id), 'promote-tab'] as const,
    postSlack: (id: string | undefined) => [...queryKeys.id(id), 'post-slack'] as const,
    postUserNotificationSettings: (id: string | undefined, userId: string | undefined) => [...queryKeys.id(id), userId, 'post-notification-settings'] as const,
    projects: () => [...queryKeys.type, 'projects'] as const,
    putIntegrationNotificationSettings: (id: string | undefined, integration: string) =>
        [...queryKeys.id(id), integration, 'put-notification-settings'] as const,
    removeEnvironment: (id: string | undefined) => [...queryKeys.id(id), 'remove-environment'] as const,
    resetData: (id: string | undefined) => [...queryKeys.id(id), 'reset-data'] as const,
    sourceMaps: (id: string | undefined) => [...queryKeys.id(id), 'source-maps'] as const,
    stacking: (id: string | undefined) => [...queryKeys.id(id), 'stacking'] as const,
    stackingPreview: (id: string | undefined, version: number | undefined) => [...queryKeys.stacking(id), 'preview', version] as const,
    testStacking: (id: string | undefined) => [...queryKeys.stacking(id), 'test'] as const,
    type: ['Project'] as const,
    updateEnvironment: (id: string | undefined) => [...queryKeys.id(id), 'update-environment'] as const,
    updateEnvironmentSettings: (id: string | undefined) => [...queryKeys.id(id), 'update-environment-settings'] as const,
    updateStacking: (id: string | undefined) => [...queryKeys.stacking(id), 'update'] as const,
    userNotificationSettings: (id: string | undefined, userId: string | undefined) => [...queryKeys.id(id), userId, 'notification-settings'] as const
};
export interface DeleteConfigParams {
    key: string;
}

export interface DeleteConfigRequest {
    route: {
        id: string | undefined;
    };
}

export interface DeleteDataParams {
    key: string;
}

export interface DeleteProjectRequest {
    route: {
        ids: string[];
    };
}

export interface DeletePromotedTabParams {
    name: string;
}

export interface DeletePromotedTabRequest {
    route: {
        id: string;
    };
}

export interface DeleteSlackRequest {
    route: {
        id: string;
    };
}

export interface EnvironmentRequest {
    route: {
        id: string | undefined;
    };
}

export interface GenerateSampleDataRequest {
    route: {
        id: string | undefined;
    };
}

export interface GetOrganizationProjectsParams {
    filter?: string;
    limit?: number;
    mode?: GetProjectsMode;
    page?: number;
    sort?: string;
}

export interface GetOrganizationProjectsRequest {
    enabled?: () => boolean;
    params?: GetOrganizationProjectsParams;
    route: {
        organizationId: string | undefined;
    };
}

export interface GetProjectConfigRequest {
    route: {
        id: string | undefined;
    };
}

export interface GetProjectIntegrationNotificationSettingsRequest {
    route: {
        id: string | undefined;
        integration: string;
    };
}

export interface GetProjectRequest {
    refetchInterval?: false | number;
    route: {
        id: string | undefined;
    };
}

export type GetProjectsMode = 'stats' | null;

export interface GetProjectsParams {
    filter?: string;
    limit?: number;
    mode?: GetProjectsMode;
    page?: number;
    sort?: string;
}

export interface GetProjectsRequest {
    params?: GetProjectsParams;
    refetchInterval?: false | number;
}

export interface GetProjectStackingPreviewRequest {
    route: {
        id: string | undefined;
    };
    /** The version to preview; the query stays idle until it is set. */
    version: () => number | undefined;
}

export interface GetProjectUserNotificationSettingsRequest {
    route: {
        id: string | undefined;
        userId: string | undefined;
    };
}

export interface PostConfigParams {
    key: string;
    value: string;
}

export interface PostConfigRequest {
    route: {
        id: string | undefined;
    };
}

export interface PostDataParams {
    key: string;
    value: string;
}

export interface PostProjectUserNotificationSettingsRequest {
    route: {
        id: string | undefined;
        userId: string | undefined;
    };
}

export interface PostPromotedTabParams {
    name: string;
}

export interface PostPromotedTabRequest {
    route: {
        id: string;
    };
}

export interface PostSlackRequest {
    route: {
        id: string | undefined;
    };
}

export interface ProjectStackingRequest {
    route: {
        id: string | undefined;
    };
}

export interface PutProjectIntegrationNotificationSettingsRequest {
    route: {
        id: string | undefined;
        integration: string;
    };
}

export interface ResetDataRequest {
    route: {
        id: string;
    };
}

export interface SourceMapRequest {
    route: {
        id: string | undefined;
    };
}

export interface SourceMapUpload {
    file: File;
    generated_file_url: string;
}

export interface UpdateProjectRequest {
    route: {
        id: string;
    };
}

export function deleteProject(request: DeleteProjectRequest) {
    const queryClient = useQueryClient();

    return createMutation<FetchClientResponse<unknown>, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.ids?.length,
        mutationFn: async () => {
            const client = useFetchClient();
            const response = await client.delete(`projects/${request.route.ids?.join(',')}`, {
                expectedStatusCodes: [202]
            });

            return response;
        },
        mutationKey: queryKeys.deleteProject(request.route.ids),
        onError: () => {
            request.route.ids?.forEach((id) =>
                queryClient.invalidateQueries({
                    queryKey: queryKeys.id(id)
                })
            );
        },
        onSuccess: async () => {
            // Drop the projects from every cached organization list right away, the way postProject adds them,
            // so lists don't show a deleted project while the refetch below is in flight.
            const deletedIds = request.route.ids ?? [];
            queryClient.setQueriesData<FetchClientResponse<ViewProject[]> | undefined>(
                {
                    queryKey: [...queryKeys.type, 'organization']
                },
                (response) => {
                    if (!Array.isArray(response?.data) || !response.data.some((project) => deletedIds.includes(project.id))) {
                        return response;
                    }

                    return {
                        ...response,
                        data: response.data.filter((project) => !deletedIds.includes(project.id))
                    };
                }
            );

            await queryClient.invalidateQueries({
                queryKey: queryKeys.type
            });
        }
    }));
}

export function deleteProjectConfig(request: DeleteConfigRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, DeleteConfigParams>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async (params: DeleteConfigParams) => {
            const client = useFetchClient();
            const response = await client.delete(`projects/${request.route.id}/config`, {
                params: {
                    key: params.key
                }
            });

            return response.ok;
        },
        mutationKey: queryKeys.deleteConfig(request.route.id),
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.config(request.route.id)
            });
        }
    }));
}

export function deleteProjectData(request: DeleteConfigRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, DeleteDataParams>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async (params: DeleteDataParams) => {
            const client = useFetchClient();
            const response = await client.delete(`projects/${request.route.id}/data`, {
                params: {
                    key: params.key
                }
            });

            return response.ok;
        },
        mutationKey: queryKeys.deleteData(request.route.id),
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        }
    }));
}

export function deleteProjectEnvironment(request: EnvironmentRequest) {
    const queryClient = useQueryClient();

    return createMutation<ProjectEnvironmentSettings, ProblemDetails, string>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (name: string) => {
            const client = useFetchClient();
            const response = await client.deleteJSON<ProjectEnvironmentSettings>(`projects/${request.route.id}/environments`, {
                params: {
                    name
                }
            });
            return response.data!;
        },
        mutationKey: queryKeys.removeEnvironment(request.route.id),
        onError: () => invalidateEnvironmentQueries(queryClient, request.route.id),
        onSuccess: (settings: ProjectEnvironmentSettings) => applyEnvironmentSettings(queryClient, request.route.id, settings)
    }));
}

export function deletePromotedTab(request: DeletePromotedTabRequest) {
    const queryClient = useQueryClient();
    return createMutation<boolean, ProblemDetails, DeletePromotedTabParams>(() => ({
        mutationFn: async (params: DeletePromotedTabParams) => {
            const client = useFetchClient();
            const response = await client.delete(`projects/${request.route.id}/promotedtabs`, {
                params: {
                    ...params
                }
            });

            return response.ok;
        },
        mutationKey: queryKeys.deletePromotedTab(request.route.id),
        onError: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        },
        onSuccess: (_: boolean, variables: { name: string }) => {
            // Update the project to reflect the demoted tab until it's updated from the server
            const previousProject = queryClient.getQueryData<ViewProject>(queryKeys.id(request.route.id));
            if (previousProject) {
                queryClient.setQueryData(queryKeys.id(request.route.id), {
                    ...previousProject,
                    promoted_tabs: (previousProject?.promoted_tabs ?? []).filter((tab) => tab !== variables.name)
                });
            }
        }
    }));
}

export function deleteSlack(request: DeleteSlackRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && request.route.id,
        mutationFn: async () => {
            const client = useFetchClient();
            const response = await client.delete(`projects/${request.route.id}/slack`);

            return response.ok;
        },
        mutationKey: queryKeys.deleteSlack(request.route.id),
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        }
    }));
}

export function deleteSourceMapMutation(request: SourceMapRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, string>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (sourceMapId: string) => {
            const client = useFetchClient();
            const response = await client.delete(`projects/${request.route.id}/source-maps/${sourceMapId}`);
            return response.ok;
        },
        mutationKey: [...queryKeys.sourceMaps(request.route.id), 'delete'],
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.sourceMaps(request.route.id)
            });
        }
    }));
}

export function generateSampleData(request: GenerateSampleDataRequest) {
    const queryClient = useQueryClient();

    return createMutation<WorkInProgressResult, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async () => {
            const client = useFetchClient();
            const response = await client.postJSON<WorkInProgressResult>(`projects/${request.route.id}/sample-data`, undefined, {
                expectedStatusCodes: [202]
            });

            return response.data!;
        },
        mutationKey: queryKeys.generateSampleData(request.route.id),
        // The request starts a background task; show it in the progress panel.
        onSuccess: () => invalidateTaskQueries(queryClient)
    }));
}

export function getOrganizationProjectsQuery(request: GetOrganizationProjectsRequest) {
    const queryClient = useQueryClient();

    return createQuery<FetchClientResponse<ViewProject[]>, ProblemDetails>(() => {
        const requestEnabled = request.enabled?.() ?? true;

        return {
            enabled: () => !!accessToken.current && !!request.route.organizationId && requestEnabled,
            onSuccess: (data: FetchClientResponse<ViewProject[]>) => {
                data.data?.forEach((project) => {
                    queryClient.setQueryData(queryKeys.id(project.id!), project);
                });
            },
            queryClient,
            queryFn: async ({ signal }: { signal: AbortSignal }) => {
                const client = useFetchClient();
                const response = await client.getJSON<ViewProject[]>(`organizations/${request.route.organizationId}/projects`, {
                    params: {
                        ...request.params,
                        limit: request.params?.limit ?? 1000
                    },
                    signal
                });

                return response;
            },
            queryKey: [
                ...queryKeys.organization(request.route.organizationId),
                {
                    params: request.params
                }
            ]
        };
    });
}

export function getProjectConfig(request: GetProjectConfigRequest) {
    return createQuery<ClientConfiguration, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        queryFn: async ({ signal }: { signal: AbortSignal }) => {
            const client = useFetchClient();
            const response = await client.getJSON<ClientConfiguration>(`projects/${request.route.id}/config`, {
                signal
            });

            return response.data!;
        },
        queryKey: queryKeys.config(request.route.id)
    }));
}

export function getProjectDiscardedEnvironments(request: EnvironmentRequest) {
    return createQuery<ProjectDiscardedEnvironments, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        queryFn: async ({ signal }: { signal: AbortSignal }) => {
            const client = useFetchClient();
            const response = await client.getJSON<ProjectDiscardedEnvironments>(`projects/${request.route.id}/environments/discarded`, {
                signal
            });
            return response.data!;
        },
        queryKey: queryKeys.discardedEnvironments(request.route.id)
    }));
}

export function getProjectIntegrationNotificationSettings(request: GetProjectIntegrationNotificationSettingsRequest) {
    return createQuery<NotificationSettings, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        queryFn: async ({ signal }: { signal: AbortSignal }) => {
            const client = useFetchClient();
            const response = await client.getJSON<NotificationSettings>(`projects/${request.route.id}/${request.route.integration}/notifications`, {
                signal
            });

            return response.data!;
        },
        queryKey: queryKeys.integrationNotificationSettings(request.route.id, request.route.integration)
    }));
}

export function getProjectQuery(request: GetProjectRequest) {
    return createQuery<ViewProject, ProblemDetails>(() => {
        const id = request.route.id;

        return {
            enabled: () => !!accessToken.current && !!id,
            // Like event and stack reads, finish across remounts so the next observer can reuse the result.
            queryFn: async () => {
                const client = useFetchClient();
                const response = await client.getJSON<ViewProject>(`projects/${id}`);

                return response.data!;
            },
            queryKey: queryKeys.id(id),
            refetchInterval: request.refetchInterval
        };
    });
}

export function getProjectsQuery(request: GetProjectsRequest) {
    const queryClient = useQueryClient();

    return createQuery<FetchClientResponse<ViewProject[]>, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current,
        onSuccess: (data: FetchClientResponse<ViewProject[]>) => {
            data.data?.forEach((project) => {
                queryClient.setQueryData(queryKeys.id(project.id!), project);
            });
        },
        queryClient,
        queryFn: async ({ signal }: { signal: AbortSignal }) => {
            const client = useFetchClient();
            const response = await client.getJSON<ViewProject[]>('projects', {
                params: {
                    ...request.params,
                    limit: request.params?.limit ?? 1000
                },
                signal
            });

            return response;
        },
        queryKey: [
            ...queryKeys.projects(),
            {
                params: request.params
            }
        ],
        refetchInterval: request.refetchInterval
    }));
}

export function getProjectStackingPreviewQuery(request: GetProjectStackingPreviewRequest) {
    return createQuery<StackingPreview, ProblemDetails>(() => {
        const version = request.version();

        return {
            enabled: () => !!accessToken.current && !!request.route.id && version !== undefined,
            // A preview is a sample of live data and the project may change under it, so never reuse it.
            gcTime: 0,
            queryFn: async ({ signal }: { signal: AbortSignal }) => {
                const client = useFetchClient();
                const response = await client.getJSON<StackingPreview>(`projects/${request.route.id}/stacking/preview`, {
                    params: {
                        version
                    },
                    signal
                });

                return response.data!;
            },
            queryKey: queryKeys.stackingPreview(request.route.id, version),
            staleTime: 0
        };
    });
}

export function getProjectStackingQuery(request: ProjectStackingRequest) {
    return createQuery<ProjectStackingSettings, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        queryFn: async ({ signal }: { signal: AbortSignal }) => {
            const client = useFetchClient();
            const response = await client.getJSON<ProjectStackingSettings>(`projects/${request.route.id}/stacking`, {
                signal
            });

            return response.data!;
        },
        queryKey: queryKeys.stacking(request.route.id)
    }));
}

export function getProjectUserNotificationSettings(request: GetProjectUserNotificationSettingsRequest) {
    return createQuery<NotificationSettings, ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id && !!request.route.userId,
        queryFn: async ({ signal }: { signal: AbortSignal }) => {
            const client = useFetchClient();
            const response = await client.getJSON<NotificationSettings>(`users/${request.route.userId}/projects/${request.route.id}/notifications`, {
                signal
            });

            return response.data!;
        },
        queryKey: queryKeys.userNotificationSettings(request.route.id, request.route.userId)
    }));
}

export function getSourceMapsQuery(request: SourceMapRequest) {
    return createQuery<SourceMapArtifact[], ProblemDetails>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        queryFn: async ({ signal }: { signal: AbortSignal }) => {
            const client = useFetchClient();
            const response = await client.getJSON<SourceMapArtifact[]>(`projects/${request.route.id}/source-maps`, {
                signal
            });
            return response.data!;
        },
        queryKey: queryKeys.sourceMaps(request.route.id)
    }));
}

export function patchProjectEnvironment(request: EnvironmentRequest) {
    const queryClient = useQueryClient();

    return createMutation<ProjectEnvironmentSettings, ProblemDetails, { changes: UpdateProjectEnvironment; name: string }>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async ({ changes, name }) => {
            const client = useFetchClient();
            const response = await client.patchJSON<ProjectEnvironmentSettings>(`projects/${request.route.id}/environments`, changes, {
                params: {
                    name
                }
            });
            return response.data!;
        },
        mutationKey: queryKeys.updateEnvironment(request.route.id),
        onError: () => invalidateEnvironmentQueries(queryClient, request.route.id),
        onSuccess: (settings: ProjectEnvironmentSettings) => applyEnvironmentSettings(queryClient, request.route.id, settings)
    }));
}

export function postProject() {
    const queryClient = useQueryClient();

    return createMutation<ViewProject, ProblemDetails, NewProject>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async (project: NewProject) => {
            const client = useFetchClient();
            const response = await client.postJSON<ViewProject>('projects', project);
            return response.data!;
        },
        mutationKey: queryKeys.postProject(),
        onSuccess: async (project: ViewProject) => {
            queryClient.setQueryData(queryKeys.id(project.id), project);

            // Add the project to every cached list for its organization. The invalidation below refetches them,
            // and the API makes new projects searchable before responding, so the refetch includes it too.
            const organizationProjectsFilter = {
                queryKey: queryKeys.organization(project.organization_id)
            };
            queryClient.setQueriesData<FetchClientResponse<ViewProject[]> | undefined>(organizationProjectsFilter, (response) => {
                // The prefix also matches non-list queries for the organization; only extend project arrays.
                if (!response || !Array.isArray(response.data) || response.data.some((existingProject) => existingProject.id === project.id)) {
                    return response;
                }

                return {
                    ...response,
                    data: [...response.data, project]
                };
            });

            await queryClient.invalidateQueries({
                queryKey: queryKeys.type
            });
        }
    }));
}

export function postProjectConfig(request: PostConfigRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, PostConfigParams>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async (params: PostConfigParams) => {
            const client = useFetchClient();
            const response = await client.post(
                `projects/${request.route.id}/config`,
                <StringValueFromBody>{
                    value: params.value
                },
                {
                    params: {
                        key: params.key
                    }
                }
            );

            return response.ok;
        },
        mutationKey: queryKeys.postConfig(request.route.id),
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.config(request.route.id)
            });
        }
    }));
}

export function postProjectData(request: PostConfigRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, PostDataParams>(() => ({
        enabled: () => !!accessToken.current,
        mutationFn: async (params: PostDataParams) => {
            const client = useFetchClient();
            const response = await client.post(
                `projects/${request.route.id}/data`,
                <StringValueFromBody>{
                    value: params.value
                },
                {
                    params: {
                        key: params.key
                    }
                }
            );

            return response.ok;
        },
        mutationKey: queryKeys.postData(request.route.id),
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        }
    }));
}

export function postProjectEnvironment(request: EnvironmentRequest) {
    const queryClient = useQueryClient();

    return createMutation<ProjectEnvironmentSettings, ProblemDetails, NewProjectEnvironment>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (environment: NewProjectEnvironment) => {
            const client = useFetchClient();
            const response = await client.postJSON<ProjectEnvironmentSettings>(`projects/${request.route.id}/environments`, environment);
            return response.data!;
        },
        mutationKey: queryKeys.addEnvironment(request.route.id),
        onSuccess: (settings: ProjectEnvironmentSettings) => applyEnvironmentSettings(queryClient, request.route.id, settings)
    }));
}

export function postProjectStackingTestMutation(request: ProjectStackingRequest) {
    return createMutation<StackingPreview, ProblemDetails, TestStackingRules>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (params: TestStackingRules) => {
            const client = useFetchClient();
            const response = await client.postJSON<StackingPreview>(`projects/${request.route.id}/stacking/test`, params);

            return response.data!;
        },
        mutationKey: queryKeys.testStacking(request.route.id)
    }));
}

export function postProjectUserNotificationSettings(request: PostProjectUserNotificationSettingsRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, NotificationSettings>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id && !!request.route.userId,
        mutationFn: async (settings: NotificationSettings) => {
            const client = useFetchClient();
            const response = await client.post(`users/${request.route.userId}/projects/${request.route.id}/notifications`, settings);
            return response.ok;
        },
        mutationKey: queryKeys.postUserNotificationSettings(request.route.id, request.route.userId),
        onSuccess: (_: boolean, variables: NotificationSettings) => {
            queryClient.setQueryData(queryKeys.userNotificationSettings(request.route.id, request.route.userId), variables);
        }
    }));
}

export function postPromotedTab(request: PostPromotedTabRequest) {
    const queryClient = useQueryClient();
    return createMutation<boolean, ProblemDetails, PostPromotedTabParams>(() => ({
        mutationFn: async (params: PostPromotedTabParams) => {
            const client = useFetchClient();
            const response = await client.postJSON(
                `projects/${request.route.id}/promotedtabs`,
                {},
                {
                    params: {
                        ...params
                    }
                }
            );

            return response.ok;
        },
        mutationKey: queryKeys.postPromotedTab(request.route.id),
        onError: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        },
        onSuccess: (_: boolean, variables: { name: string }) => {
            // Update the project to reflect the new promoted tab until it's updated from the server
            const previousProject = queryClient.getQueryData<ViewProject>(queryKeys.id(request.route.id));
            if (previousProject) {
                queryClient.setQueryData(queryKeys.id(request.route.id), {
                    ...previousProject,
                    promoted_tabs: [...(previousProject?.promoted_tabs ?? []), variables.name]
                });
            }
        }
    }));
}

export function postSlack(request: PostSlackRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, string>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (code: string) => {
            const client = useFetchClient();
            const response = await client.post(`projects/${request.route.id}/slack`, undefined, {
                params: {
                    code
                }
            });

            return response.ok;
        },
        mutationKey: queryKeys.postSlack(request.route.id),
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.integrationNotificationSettings(request.route.id, 'slack')
            });
        }
    }));
}

export function postSourceMapMutation(request: SourceMapRequest) {
    const queryClient = useQueryClient();

    return createMutation<SourceMapArtifact, ProblemDetails, SourceMapUpload>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (sourceMap: SourceMapUpload) => {
            const data = new FormData();
            data.append('generated_file_url', sourceMap.generated_file_url);
            data.append('file', sourceMap.file);
            return await fetchApiJson<SourceMapArtifact>(`projects/${request.route.id}/source-maps`, {
                body: data,
                method: 'POST'
            });
        },
        mutationKey: [...queryKeys.sourceMaps(request.route.id), 'post'],
        onSuccess: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.sourceMaps(request.route.id)
            });
        }
    }));
}

export function putProjectEnvironmentSettings(request: EnvironmentRequest) {
    const queryClient = useQueryClient();

    return createMutation<ProjectEnvironmentSettings, ProblemDetails, UpdateProjectEnvironmentSettings>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (settings: UpdateProjectEnvironmentSettings) => {
            const client = useFetchClient();
            const response = await client.putJSON<ProjectEnvironmentSettings>(`projects/${request.route.id}/environments/settings`, settings);
            return response.data!;
        },
        mutationKey: queryKeys.updateEnvironmentSettings(request.route.id),
        onError: () => invalidateEnvironmentQueries(queryClient, request.route.id),
        onSuccess: (settings: ProjectEnvironmentSettings) => applyEnvironmentSettings(queryClient, request.route.id, settings)
    }));
}

export function putProjectIntegrationNotificationSettings(request: PutProjectIntegrationNotificationSettingsRequest) {
    const queryClient = useQueryClient();

    return createMutation<boolean, ProblemDetails, NotificationSettings>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (settings: NotificationSettings) => {
            const client = useFetchClient();
            const response = await client.put(`projects/${request.route.id}/${request.route.integration}/notifications`, settings);
            return response.ok;
        },
        mutationKey: queryKeys.putIntegrationNotificationSettings(request.route.id, request.route.integration),
        onSuccess: (_: boolean, variables: NotificationSettings) => {
            queryClient.setQueryData(queryKeys.integrationNotificationSettings(request.route.id, request.route.integration), variables);
        }
    }));
}

export function putProjectStackingMutation(request: ProjectStackingRequest) {
    const queryClient = useQueryClient();

    return createMutation<ProjectStackingSettings, ProblemDetails, UpdateProjectStackingSettings>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (params: UpdateProjectStackingSettings) => {
            const client = useFetchClient();
            const response = await client.putJSON<ProjectStackingSettings>(`projects/${request.route.id}/stacking`, params);

            return response.data!;
        },
        mutationKey: queryKeys.updateStacking(request.route.id),
        onSuccess: (stacking: ProjectStackingSettings) => {
            queryClient.setQueryData(queryKeys.stacking(request.route.id), stacking);
            // Previews compare against the old settings; drop them so the next one is computed fresh.
            queryClient.removeQueries({
                queryKey: [...queryKeys.stacking(request.route.id), 'preview']
            });
        }
    }));
}

export function resetData(request: ResetDataRequest) {
    const queryClient = useQueryClient();

    return createMutation<WorkInProgressResult, ProblemDetails, void>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async () => {
            const client = useFetchClient();
            const response = await client.postJSON<WorkInProgressResult>(`projects/${request.route.id}/reset-data`, undefined, {
                expectedStatusCodes: [202]
            });

            return response.data!;
        },
        mutationKey: queryKeys.resetData(request.route.id),
        // The request starts a background task; show it in the progress panel.
        onSuccess: () => invalidateTaskQueries(queryClient)
    }));
}

export function updateProject(request: UpdateProjectRequest) {
    const queryClient = useQueryClient();

    return createMutation<ViewProject, ProblemDetails, UpdateProject>(() => ({
        enabled: () => !!accessToken.current && !!request.route.id,
        mutationFn: async (data: UpdateProject) => {
            const client = useFetchClient();
            const response = await client.patchJSON<ViewProject>(`projects/${request.route.id}`, data);
            return response.data!;
        },
        onError: () => {
            queryClient.invalidateQueries({
                queryKey: queryKeys.id(request.route.id)
            });
        },
        onSuccess: async (project: ViewProject) => {
            queryClient.setQueryData(queryKeys.id(request.route.id), project);
            await Promise.all([
                queryClient.invalidateQueries({
                    queryKey: queryKeys.organization(project.organization_id)
                }),
                queryClient.invalidateQueries({
                    queryKey: queryKeys.projects()
                }),
                invalidateProjectSummaryQueries(queryClient)
            ]);
        }
    }));
}

/** Shows the saved environment settings on the project right away, then refreshes everything that lists environments. */
async function applyEnvironmentSettings(queryClient: QueryClient, id: string | undefined, settings: ProjectEnvironmentSettings) {
    const project = queryClient.getQueryData<ViewProject>(queryKeys.id(id));
    if (project) {
        queryClient.setQueryData<ViewProject>(queryKeys.id(id), {
            ...project,
            discard_events_without_environment: settings.discard_events_without_environment,
            discard_unlisted_environments: settings.discard_unlisted_environments,
            environments: settings.environments,
            notify_other_environments: settings.notify_other_environments
        });
    }

    await invalidateEnvironmentQueries(queryClient, id, project?.organization_id);
}

async function invalidateEnvironmentQueries(queryClient: QueryClient, id: string | undefined, organizationId?: string) {
    await Promise.all([
        // The project key is a prefix of the discarded names key, so this refreshes both.
        queryClient.invalidateQueries({
            queryKey: queryKeys.id(id)
        }),
        queryClient.invalidateQueries({
            queryKey: queryKeys.projects()
        }),
        organizationId
            ? queryClient.invalidateQueries({
                  queryKey: queryKeys.organization(organizationId)
              })
            : Promise.resolve()
    ]);
}
