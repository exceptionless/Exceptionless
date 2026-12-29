import { MutationObserver, type MutationObserverOptions, QueryClient, QueryObserver, type QueryObserverOptions } from '@tanstack/svelte-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { NotificationSettings, ViewProject } from './models';

import {
    deleteProject,
    deleteProjectData,
    getPendingProjectUserNotificationSettingsSaves,
    getProjectQuery,
    getProjectsQuery,
    getProjectUserNotificationSettings,
    postProjectData,
    postProjectUserNotificationSettings,
    queryKeys
} from './api.svelte';

const mocks = vi.hoisted(() => ({
    createMutation: vi.fn<(options: () => MutationObserverOptions<unknown, Error, void>) => void>(),
    createQuery: vi.fn<(options: () => QueryObserverOptions<ViewProject>) => void>(),
    delete: vi.fn(),
    getJSON: vi.fn(),
    post: vi.fn(),
    queryClient: undefined as QueryClient | undefined
}));
vi.mock('#features/auth/index.svelte.ts', () => ({ accessToken: { current: 'test-token' } }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ delete: mocks.delete, getJSON: mocks.getJSON, post: mocks.post })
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

    it('shows a save at once, then reads a rule from another tab whose refresh the save cancelled', async () => {
        // Arrange
        const route = { id: 'project-id', userId: 'user-id' };
        const queryKey = queryKeys.userNotificationSettings(route.id, route.userId);
        const saved = { rate_notifications: ['added in another tab'], report_new_errors: true };
        const refresh = Promise.withResolvers<{ data: unknown }>();
        mocks.getJSON
            .mockResolvedValueOnce({ data: { rate_notifications: [], report_new_errors: false } })
            .mockReturnValueOnce(new Promise(() => {}))
            .mockReturnValueOnce(refresh.promise);
        mocks.post.mockResolvedValue({ ok: true });
        getProjectUserNotificationSettings({ route });
        postProjectUserNotificationSettings({ route: { userId: route.userId } });
        const observer = new QueryObserver(client, mocks.createQuery.mock.calls[0]![0]());
        const stop = observer.subscribe(() => {});
        await vi.waitUntil(() => observer.getCurrentResult().data);
        void client.invalidateQueries({ queryKey });
        const mutation = new MutationObserver(client, mocks.createMutation.mock.calls[0]![0]());

        // Act
        await mutation.mutate({ projectId: route.id, settings: { report_new_errors: true } } as never);
        const shownAtOnce = observer.getCurrentResult().data;
        refresh.resolve({ data: saved });
        await vi.waitUntil(() => !observer.getCurrentResult().isFetching);

        // Assert
        const path = 'users/user-id/projects/project-id/notifications';
        expect(mocks.getJSON).toHaveBeenLastCalledWith(path, { signal: expect.any(AbortSignal) });
        expect(mocks.post).toHaveBeenCalledExactlyOnceWith(path, { report_new_errors: true });
        expect(shownAtOnce).toEqual({ rate_notifications: [], report_new_errors: true });
        expect(observer.getCurrentResult().data).toEqual(saved);
        stop();
    });

    it('updates the cached settings of the saved project and keeps its rate notifications when they are left out', async () => {
        // Arrange
        const rateNotifications = [{ cooldown_minutes: 60, events: 'Errors', threshold: 100, window_minutes: 5 }];
        const queryKey = queryKeys.userNotificationSettings('project-id', 'user-id');
        const otherQueryKey = queryKeys.userNotificationSettings('other-project-id', 'user-id');
        client.setQueryData(queryKey, { rate_notifications: rateNotifications, report_new_errors: false });
        client.setQueryData(otherQueryKey, { rate_notifications: [], report_new_errors: false });
        mocks.post.mockResolvedValue({ ok: true });
        postProjectUserNotificationSettings({ route: { userId: 'user-id' } });
        const mutation = new MutationObserver(client, mocks.createMutation.mock.calls[0]![0]());

        // Act
        await mutation.mutate({ projectId: 'project-id', settings: { report_new_errors: true } } as never);

        // Assert
        expect(mocks.post).toHaveBeenCalledExactlyOnceWith('users/user-id/projects/project-id/notifications', { report_new_errors: true });
        expect(client.getQueryData<NotificationSettings>(queryKey)).toEqual({ rate_notifications: rateNotifications, report_new_errors: true });
        expect(client.getQueryData<NotificationSettings>(otherQueryKey)).toEqual({ rate_notifications: [], report_new_errors: false });
    });

    it('saves notification settings one at a time and counts the unfinished saves of each project', async () => {
        // Arrange
        const first = Promise.withResolvers<{ ok: boolean }>();
        mocks.post.mockReturnValueOnce(first.promise).mockResolvedValue({ ok: true });
        postProjectUserNotificationSettings({ route: { userId: 'user-id' } });
        const mutation = new MutationObserver(client, mocks.createMutation.mock.calls[0]![0]());
        const pending = getPendingProjectUserNotificationSettingsSaves({ route: { id: 'project-id', userId: 'user-id' } });
        const otherPending = getPendingProjectUserNotificationSettingsSaves({ route: { id: 'other-project-id', userId: 'user-id' } });

        // Act
        const saves = [true, false].map((report_new_errors) => mutation.mutate({ projectId: 'project-id', settings: { report_new_errors } } as never));
        await vi.waitUntil(() => mocks.post.mock.calls.length > 0);
        const whileSaving = { other: otherPending.current, pending: pending.current, posts: mocks.post.mock.calls.length };
        first.resolve({ ok: true });
        await Promise.all(saves);

        // Assert
        expect(whileSaving).toEqual({ other: 0, pending: 2, posts: 1 });
        expect(mocks.post).toHaveBeenCalledTimes(2);
        expect(pending.current).toBe(0);
    });

    it('keeps saved notification settings when a read that started before the save finishes later', async () => {
        // Arrange
        const queryKey = queryKeys.userNotificationSettings('project-id', 'user-id');
        const staleRead = Promise.withResolvers<NotificationSettings>();
        client.setQueryData(queryKey, { rate_notifications: ['removed'] });
        const read = client.fetchQuery({ queryFn: () => staleRead.promise, queryKey }).catch(() => undefined);
        mocks.post.mockResolvedValue({ ok: true });
        postProjectUserNotificationSettings({ route: { userId: 'user-id' } });
        const mutation = new MutationObserver(client, mocks.createMutation.mock.calls[0]![0]());

        // Act
        await mutation.mutate({ projectId: 'project-id', settings: { rate_notifications: [] } } as never);
        staleRead.resolve({ rate_notifications: ['removed'] } as never);
        await read;

        // Assert
        expect(client.getQueryData<NotificationSettings>(queryKey)).toEqual({ rate_notifications: [] });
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
