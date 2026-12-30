import { MutationObserver, type MutationObserverOptions, QueryClient, QueryObserver, type QueryObserverOptions } from '@tanstack/svelte-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { NotificationSettings, ViewProject } from './models';

import {
    deleteProject,
    deleteProjectData,
    getProjectQuery,
    getProjectsQuery,
    getProjectStackingPreviewQuery,
    getProjectStackingQuery,
    getProjectUserNotificationSettings,
    postProjectData,
    postProjectUserNotificationSettings,
    putProjectStackingMutation,
    queryKeys
} from './api.svelte';

const mocks = vi.hoisted(() => ({
    createMutation: vi.fn<(options: () => MutationObserverOptions<unknown, Error, void>) => void>(),
    createQuery: vi.fn<(options: () => QueryObserverOptions<ViewProject>) => void>(),
    delete: vi.fn(),
    getJSON: vi.fn(),
    post: vi.fn(),
    putJSON: vi.fn(),
    queryClient: undefined as QueryClient | undefined
}));
vi.mock('#features/auth/index.svelte.ts', () => ({ accessToken: { current: 'test-token' } }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ delete: mocks.delete, getJSON: mocks.getJSON, post: mocks.post, putJSON: mocks.putJSON })
}));
vi.mock('@tanstack/svelte-query', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@tanstack/svelte-query')>()),
    createMutation: mocks.createMutation,
    createQuery: mocks.createQuery,
    useQueryClient: () => mocks.queryClient
}));

describe('project read lifecycle', () => {
    let client: QueryClient;
    const project: ViewProject = {
        created_utc: '2026-09-05T00:00:00Z',
        delete_bot_data_enabled: false,
        discard_events_without_environment: false,
        discard_unlisted_environments: false,
        environments: [],
        event_count: 0,
        has_premium_features: false,
        has_slack_integration: false,
        id: 'project-id',
        name: 'Example',
        notify_other_environments: true,
        organization_id: 'organization-id',
        organization_name: 'Example organization',
        promoted_tabs: [],
        stack_count: 0,
        usage: [],
        usage_hours: []
    };

    beforeEach(() => {
        vi.resetAllMocks();
        client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
        mocks.queryClient = client;
    });

    afterEach(() => client.clear());

    it('reuses an in-flight read after its last observer unmounts', async () => {
        // Arrange
        const pending = Promise.withResolvers<{ data: ViewProject }>();
        mocks.getJSON.mockReturnValue(pending.promise);
        getProjectQuery({ route: { id: 'project-id' } });
        const options = mocks.createQuery.mock.calls[0]![0]();
        const first = new QueryObserver(client, options);
        const unsubscribe = first.subscribe(() => {});
        await vi.waitFor(() => expect(mocks.getJSON).toHaveBeenCalledOnce());

        // Act
        unsubscribe();
        const second = new QueryObserver(client, options);
        const stop = second.subscribe(() => {});
        pending.resolve({ data: project });

        // Assert
        await vi.waitFor(() => expect(second.getCurrentResult().data).toEqual(project));
        expect(mocks.getJSON).toHaveBeenCalledExactlyOnceWith('projects/project-id');
        stop();
    });

    it.each(['cancel', 'clear'])('does not cache a late response after explicit %s', async (operation) => {
        // Arrange
        const pending = Promise.withResolvers<{ data: ViewProject }>();
        mocks.getJSON.mockReturnValue(pending.promise);
        getProjectQuery({ route: { id: 'project-id' } });
        const observer = new QueryObserver(client, mocks.createQuery.mock.calls[0]![0]());
        const stop = observer.subscribe(() => {});
        await vi.waitFor(() => expect(mocks.getJSON).toHaveBeenCalledOnce());

        // Act
        if (operation === 'cancel') {
            await client.cancelQueries({ queryKey: queryKeys.id('project-id') });
        } else {
            client.clear();
        }
        pending.resolve({ data: project });
        await vi.waitFor(() => expect(mocks.getJSON.mock.settledResults[0]?.type).toBe('fulfilled'));

        // Assert
        expect(client.getQueryData(queryKeys.id('project-id'))).toBeUndefined();
        stop();
    });

    it('marks the all-projects list stale when the project query type is invalidated', async () => {
        // Arrange
        mocks.getJSON.mockResolvedValue({ data: [project] });
        getProjectsQuery({ params: { mode: 'stats' } });
        const observer = new QueryObserver(client, mocks.createQuery.mock.calls[0]![0]());
        const stop = observer.subscribe(() => {});
        await vi.waitFor(() => expect(observer.getCurrentResult().data?.data).toEqual([project]));
        const queryKey = observer.getCurrentQuery().queryKey;
        expect(client.getQueryState(queryKey)?.isInvalidated).toBe(false);

        // Act
        await client.invalidateQueries({ queryKey: queryKeys.type, refetchType: 'none' });

        // Assert
        expect(queryKey.slice(0, 2)).toEqual(queryKeys.projects());
        expect(client.getQueryState(queryKey)?.isInvalidated).toBe(true);
        stop();
    });

    it('removes deleted projects from cached organization lists and refreshes the project queries', async () => {
        // Arrange
        const otherProject = { ...project, id: 'other-project-id' };
        const listKey = (organizationId: string) => [...queryKeys.organization(organizationId), { params: { limit: 1000 } }];
        client.setQueryData(listKey('organization-id'), { data: [project, otherProject] });
        client.setQueryData(listKey('other-organization-id'), { data: [{ ...project, id: 'unrelated-project-id' }] });
        deleteProject({ route: { ids: ['project-id'] } });
        const options = mocks.createMutation.mock.calls[0]![0]();

        // Act
        await options.onSuccess!(undefined as never, undefined as never, undefined as never, undefined as never);

        // Assert
        expect(client.getQueryData<{ data: ViewProject[] }>(listKey('organization-id'))?.data.map((p) => p.id)).toEqual(['other-project-id']);
        expect(client.getQueryData<{ data: ViewProject[] }>(listKey('other-organization-id'))?.data.map((p) => p.id)).toEqual(['unrelated-project-id']);
        expect(client.getQueryState(listKey('organization-id'))?.isInvalidated).toBe(true);
    });

    it('shows saved notification settings without reading them again', async () => {
        // Arrange
        const route = { id: 'project-id', userId: 'user-id' };
        mocks.getJSON.mockResolvedValue({ data: { report_new_errors: false } });
        mocks.post.mockResolvedValue({ ok: true });
        getProjectUserNotificationSettings({ route });
        postProjectUserNotificationSettings({ route });
        const observer = new QueryObserver(client, mocks.createQuery.mock.calls[0]![0]());
        const stop = observer.subscribe(() => {});
        await vi.waitUntil(() => observer.getCurrentResult().data);
        const loaded = observer.getCurrentResult().data;
        const mutation = new MutationObserver(client, mocks.createMutation.mock.calls[0]![0]());

        // Act
        await mutation.mutate({ report_new_errors: true } as NotificationSettings as never);

        // Assert
        const path = 'users/user-id/projects/project-id/notifications';
        expect(loaded).toEqual({ report_new_errors: false });
        expect(mocks.getJSON).toHaveBeenCalledExactlyOnceWith(path, { signal: expect.any(AbortSignal) });
        expect(mocks.post).toHaveBeenCalledExactlyOnceWith(path, { report_new_errors: true });
        expect(observer.getCurrentResult().data).toEqual({ report_new_errors: true });
        stop();
    });
});

describe('project data mutations', () => {
    let client: QueryClient;

    beforeEach(() => {
        vi.resetAllMocks();
        client = new QueryClient();
        mocks.queryClient = client;
    });

    afterEach(() => client.clear());

    it('posts the value in the body and the key in the query string, then refreshes the project', async () => {
        // Arrange
        mocks.post.mockResolvedValue({ ok: true });
        client.setQueryData(queryKeys.id('project-id'), {});
        postProjectData({ route: { id: 'project-id' } });
        const options = mocks.createMutation.mock.calls[0]![0]();

        // Act
        const result = await options.mutationFn!({ key: 'UserNamespaces', value: 'Contoso' } as never, undefined as never);
        await options.onSuccess!(undefined as never, undefined as never, undefined as never, undefined as never);

        // Assert
        expect(result).toBe(true);
        expect(mocks.post).toHaveBeenCalledExactlyOnceWith('projects/project-id/data', { value: 'Contoso' }, { params: { key: 'UserNamespaces' } });
        expect(options.mutationKey).toEqual(queryKeys.postData('project-id'));
        expect(client.getQueryState(queryKeys.id('project-id'))?.isInvalidated).toBe(true);
    });

    it('deletes by key from the data endpoint, then refreshes the project', async () => {
        // Arrange
        mocks.delete.mockResolvedValue({ ok: true });
        client.setQueryData(queryKeys.id('project-id'), {});
        deleteProjectData({ route: { id: 'project-id' } });
        const options = mocks.createMutation.mock.calls[0]![0]();

        // Act
        const result = await options.mutationFn!({ key: 'CommonMethods' } as never, undefined as never);
        await options.onSuccess!(undefined as never, undefined as never, undefined as never, undefined as never);

        // Assert
        expect(result).toBe(true);
        expect(mocks.delete).toHaveBeenCalledExactlyOnceWith('projects/project-id/data', { params: { key: 'CommonMethods' } });
        expect(client.getQueryState(queryKeys.id('project-id'))?.isInvalidated).toBe(true);
    });
});

describe('project stacking', () => {
    let client: QueryClient;

    beforeEach(() => {
        vi.resetAllMocks();
        client = new QueryClient();
        mocks.queryClient = client;
    });

    afterEach(() => client.clear());

    it('reads the stacking settings of the project', async () => {
        // Arrange
        const stacking = { latest_version: 2, version: 1, versions: [] };
        mocks.getJSON.mockResolvedValue({ data: stacking });
        getProjectStackingQuery({ route: { id: 'project-id' } });
        const options = mocks.createQuery.mock.calls[0]![0]();

        // Act
        const result = await (options.queryFn as (context: unknown) => Promise<unknown>)({ signal: new AbortController().signal });

        // Assert
        expect(result).toBe(stacking);
        expect(mocks.getJSON).toHaveBeenCalledExactlyOnceWith('projects/project-id/stacking', { signal: expect.any(AbortSignal) });
        expect(options.queryKey).toEqual(queryKeys.stacking('project-id'));
    });

    it('stays idle until a version is chosen, then previews that version', async () => {
        // Arrange
        const chosen: { version?: number } = {};
        mocks.getJSON.mockResolvedValue({ data: { version: 2 } });
        getProjectStackingPreviewQuery({ route: { id: 'project-id' }, version: () => chosen.version });
        const idle = mocks.createQuery.mock.calls[0]![0]();
        chosen.version = 2;
        const options = mocks.createQuery.mock.calls[0]![0]();

        // Act
        await (options.queryFn as (context: unknown) => Promise<unknown>)({ signal: new AbortController().signal });

        // Assert
        expect((idle.enabled as () => boolean)()).toBe(false);
        expect((options.enabled as () => boolean)()).toBe(true);
        expect(mocks.getJSON).toHaveBeenCalledExactlyOnceWith('projects/project-id/stacking/preview', {
            params: { version: 2 },
            signal: expect.any(AbortSignal)
        });
        expect(options.queryKey).toEqual(queryKeys.stackingPreview('project-id', 2));
    });

    it('puts the version, stores the result and drops stale previews', async () => {
        // Arrange
        const stacking = { latest_version: 2, version: 2, versions: [] };
        mocks.putJSON.mockResolvedValue({ data: stacking });
        client.setQueryData(queryKeys.stackingPreview('project-id', 2), { events_sampled: 1 });
        putProjectStackingMutation({ route: { id: 'project-id' } });
        const options = mocks.createMutation.mock.calls[0]![0]();

        // Act
        const result = await options.mutationFn!({ version: 2 } as never, undefined as never);
        options.onSuccess!(result as never, { version: 2 } as never, undefined as never, undefined as never);

        // Assert
        expect(mocks.putJSON).toHaveBeenCalledExactlyOnceWith('projects/project-id/stacking', { version: 2 });
        expect(options.mutationKey).toEqual(queryKeys.updateStacking('project-id'));
        expect(client.getQueryData(queryKeys.stacking('project-id'))).toBe(stacking);
        expect(client.getQueryData(queryKeys.stackingPreview('project-id', 2))).toBeUndefined();
    });

    it('puts only the rules when saving rules, including an empty string to remove them', async () => {
        // Arrange
        mocks.putJSON.mockResolvedValue({ data: { latest_version: 2, rules: '', version: 2, versions: [] } });
        putProjectStackingMutation({ route: { id: 'project-id' } });
        const options = mocks.createMutation.mock.calls[0]![0]();

        // Act
        await options.mutationFn!({ rules: '' } as never, undefined as never);

        // Assert
        expect(mocks.putJSON).toHaveBeenCalledExactlyOnceWith('projects/project-id/stacking', { rules: '' });
    });
});
