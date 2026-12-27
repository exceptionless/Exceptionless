import { ProblemDetails } from '@foundatiofx/fetchclient';
import { error } from '@sveltejs/kit';
import { notifyManager, QueryClient, type QueryKey } from '@tanstack/svelte-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { tick } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { accessToken } from '#features/auth/state.svelte.ts';
import { queryKeys as organizationQueryKeys } from '#features/organizations/api.svelte.ts';
import { organization } from '#features/organizations/context.svelte.ts';
import { queryKeys as projectQueryKeys } from '#features/projects/api.svelte.ts';

import OrganizationLayout from './organization/[organizationId]/+layout.svelte';
import OrganizationBillingPage from './organization/[organizationId]/billing/+page.svelte';
import OrganizationFeaturesPage from './organization/[organizationId]/features/+page.svelte';
import OrganizationManagePage from './organization/[organizationId]/manage/+page.svelte';
import OrganizationUsagePage from './organization/[organizationId]/usage/+page.svelte';
import ProjectLayout from './project/[projectId]/+layout.svelte';
import ProjectManagePage from './project/[projectId]/manage/+page.svelte';
import ProjectUsagePage from './project/[projectId]/usage/+page.svelte';
import SettingsHarness from './settings-refresh.test-harness.svelte';

const mocks = vi.hoisted(() => ({
    getJSON: vi.fn(),
    goto: vi.fn(),
    toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() }
}));

vi.mock('$app/env/public', async () => {
    const { variables } = await import('../../env');
    return { ...Object.fromEntries(Object.keys(variables).map((name) => [name, undefined])), PUBLIC_STRIPE_PUBLISHABLE_KEY: 'pk_test' };
});
vi.mock('$app/navigation', () => ({ afterNavigate: vi.fn(), beforeNavigate: vi.fn(), goto: mocks.goto }));
vi.mock('$app/paths', () => ({ resolve: (path: string) => path.replace('/(app)', '') }));
vi.mock('$app/state', () => ({
    page: {
        params: { organizationId: 'organization-id', projectId: 'project-id' },
        state: {},
        url: new URL('https://localhost/settings')
    }
}));
vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    useFetchClient: () => ({ getJSON: mocks.getJSON })
}));

const responses: Record<string, unknown> = {
    'organizations/organization-id': {
        budget_alert_thresholds: [],
        id: 'organization-id',
        max_events_per_month: 3000,
        name: 'Example organization',
        plan_name: 'Free',
        usage: [],
        usage_hours: []
    },
    'projects/project-id': { id: 'project-id', name: 'Example project', organization_id: 'organization-id', usage: [], usage_hours: [] },
    'users/me': { id: 'user-id', roles: ['global'] }
};

const organizationQueryKey = organizationQueryKeys.id('organization-id', undefined);
const layouts = [
    {
        Layout: OrganizationLayout,
        listHref: '/organization/list',
        name: 'organization',
        path: 'organizations/organization-id',
        queryKey: organizationQueryKey
    },
    { Layout: ProjectLayout, listHref: '/project/list', name: 'project', path: 'projects/project-id', queryKey: projectQueryKeys.id('project-id') }
];

function failRequests(path: string, fail: () => unknown): void {
    mocks.getJSON.mockImplementation(async (requestPath: string) => (requestPath === path ? fail() : { data: responses[requestPath] ?? [] }));
}

function throwProblem(status: number): never {
    throw Object.assign(new ProblemDetails(), { status });
}

const unavailable = () => throwProblem(503);

const lostAccess = layouts.flatMap((layout) => [
    { ...layout, fail: () => throwProblem(403), status: 403 },
    // The response middleware raises a 404 as a SvelteKit error.
    { ...layout, fail: () => error(404, 'Not found'), status: 404 }
]);

// Applies the refresh result to the page, so a test can assert that nothing happened.
notifyManager.setScheduler((callback) => callback());

describe('settings pages when their organization or project cannot be read', () => {
    let client: QueryClient;

    async function refresh(queryKey: QueryKey): Promise<void> {
        await client.refetchQueries({ queryKey });
        await tick();
    }

    beforeEach(() => {
        accessToken.current = 'test-token';
        organization.current = 'organization-id';
        client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
        mocks.getJSON.mockImplementation(async (path: string) => ({ data: responses[path] ?? [] }));
    });

    afterEach(() => {
        cleanup();
        client.clear();
        accessToken.current = null;
        organization.current = undefined;
    });

    it.each(layouts)('keeps the $name page and its unsaved input when a refresh fails', async ({ Layout, path, queryKey }) => {
        // Arrange
        render(SettingsHarness, { client, Layout });
        await screen.findByText(/^(to )?Example (organization|project)$/);
        const input = screen.getByLabelText<HTMLInputElement>('Unsaved input');
        await userEvent.type(input, 'draft');
        failRequests(path, unavailable);

        // Act
        await refresh(queryKey);

        // Assert
        expect(client.getQueryState(queryKey)?.status).toBe('error');
        expect(mocks.goto).not.toHaveBeenCalled();
        expect(mocks.toast.error).not.toHaveBeenCalled();
        expect(screen.getByLabelText('Unsaved input')).toBe(input);
        expect(input.value).toBe('draft');
    });

    it.each(lostAccess)('leaves the $name page when a refresh returns $status', async ({ fail, Layout, listHref, name, path, queryKey }) => {
        // Arrange
        render(SettingsHarness, { client, Layout });
        await screen.findByText(/^(to )?Example (organization|project)$/);
        failRequests(path, fail);

        // Act
        await refresh(queryKey);

        // Assert
        expect(mocks.goto).toHaveBeenCalledExactlyOnceWith(listHref);
        expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith(`The ${name} "${name}-id" could not be found.`);
    });

    it.each(lostAccess)('leaves the $name page when the first load returns $status', async ({ fail, Layout, listHref, name, path }) => {
        // Arrange
        failRequests(path, fail);

        // Act
        render(SettingsHarness, { client, Layout });

        // Assert
        await waitFor(() => expect(mocks.goto).toHaveBeenCalledExactlyOnceWith(listHref));
        expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith(`The ${name} "${name}-id" could not be found.`);
    });

    it.each(layouts)('reports a load failure in place when the first $name load fails for a temporary reason', async ({ Layout, name, path }) => {
        // Arrange
        failRequests(path, unavailable);

        // Act
        render(SettingsHarness, { client, Layout });

        // Assert
        expect(await screen.findByText(`Unable to load ${name} data.`)).toBeTruthy();
        expect(screen.queryByLabelText('Unsaved input')).toBeNull();
        expect(mocks.goto).not.toHaveBeenCalled();
        expect(mocks.toast.error).not.toHaveBeenCalled();
    });

    it.each([
        { content: 'Free', Layout: OrganizationLayout, name: 'organization billing', Page: OrganizationBillingPage },
        { content: 'Free', Layout: OrganizationLayout, name: 'organization usage', Page: OrganizationUsagePage },
        { content: 'Manage organization features', Layout: OrganizationLayout, name: 'organization features', Page: OrganizationFeaturesPage },
        { content: 'Free', Layout: ProjectLayout, name: 'project usage', Page: ProjectUsagePage }
    ])('keeps showing $name when a refresh fails', async ({ content, Layout, Page }) => {
        // Arrange
        render(SettingsHarness, { client, Layout, Page });
        const element = await screen.findByText(content);
        failRequests('organizations/organization-id', unavailable);

        // Act
        await refresh(organizationQueryKey);

        // Assert
        expect(client.getQueryState(organizationQueryKey)?.status).toBe('error');
        expect(element.isConnected).toBe(true);
        expect(screen.queryByText(/^Unable to load/)).toBeNull();
    });

    it.each([
        {
            ...layouts[0]!,
            Page: OrganizationManagePage,
            steps: [
                { name: 'Delete', role: 'button' },
                { name: 'Delete Organization', role: 'menuitem' }
            ]
        },
        { ...layouts[1]!, Page: ProjectManagePage, steps: [{ name: 'Delete project', role: 'button' }] }
    ])('keeps the delete $name confirmation open when a refresh fails', async ({ Layout, Page, path, queryKey, steps }) => {
        // Arrange
        render(SettingsHarness, { client, Layout, Page });
        for (const { name, role } of steps) {
            // Without layout in jsdom, an open menu still counts as hidden.
            await fireEvent.click(await screen.findByRole(role, { hidden: true, name }));
        }
        const dialog = await screen.findByRole('alertdialog');
        failRequests(path, unavailable);

        // Act
        await refresh(queryKey);

        // Assert
        expect(client.getQueryState(queryKey)?.status).toBe('error');
        expect(dialog.isConnected).toBe(true);
    });
});
