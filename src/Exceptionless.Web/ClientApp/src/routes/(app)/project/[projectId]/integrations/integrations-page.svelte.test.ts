import { ProblemDetails } from '@foundatiofx/fetchclient';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { flushSync } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const { mocks, organizationId, projectId } = vi.hoisted(() => {
    const organizationId = '1'.repeat(24);
    const mocks = {
        addSlack: vi.fn(),
        addWebhook: vi.fn(),
        organization: { current: organizationId },
        removeSlack: vi.fn(),
        saveSettings: vi.fn(),
        slackAppId: '' as string | undefined,
        slackLogin: vi.fn(),
        toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() }
    };

    return { mocks, organizationId, projectId: '2'.repeat(24) };
});

interface TestRequest {
    route: { id?: string; integration?: string };
}

const pageState = $state({ params: { projectId } });
const queryParams = $state<{ limit?: number }>({});
let organization = $state<{ has_premium_features: boolean }>();
let project = $state<{ has_slack_integration: boolean; organization_id: string }>();

vi.mock('$app/env/public', async () => {
    const { variables } = await import('../../../../../env.ts');
    const values = Object.fromEntries(Object.keys(variables).map((name) => [name, undefined]));
    return Object.defineProperty(values, 'PUBLIC_SLACK_APPID', { get: () => mocks.slackAppId });
});
vi.mock('$app/state', () => ({
    get page() {
        return pageState;
    }
}));
vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));
vi.mock('#shared/query-params/index.ts', () => ({ createQueryParameters: () => queryParams }));
vi.mock('#features/auth/index.svelte.ts', () => ({ slackOAuthLogin: mocks.slackLogin }));
vi.mock('#features/organizations/api.svelte.ts', () => ({
    getOrganizationQuery: ({ route }: TestRequest) => {
        const read = () => (route.id === project?.organization_id ? organization : undefined);
        return {
            get data() {
                return read();
            },
            get isSuccess() {
                return !!read();
            }
        };
    }
}));
vi.mock('#features/organizations/context.svelte.ts', () => ({ organization: mocks.organization }));
vi.mock('#features/projects/api.svelte.ts', () => ({
    deleteSlack: ({ route }: TestRequest) => ({ mutateAsync: () => mocks.removeSlack({ ...route }) }),
    getProjectIntegrationNotificationSettings: () => ({ data: { report_new_errors: true, send_daily_summary: false } }),
    getProjectQuery: () => ({
        get data() {
            return project;
        }
    }),
    postSlack: ({ route }: TestRequest) => ({ mutateAsync: (code: string) => mocks.addSlack({ ...route }, code) }),
    putProjectIntegrationNotificationSettings: ({ route }: TestRequest) => ({
        mutateAsync: (settings: unknown) => mocks.saveSettings({ ...route }, settings)
    })
}));
vi.mock('#features/webhooks/api.svelte.ts', () => ({
    deleteWebhook: () => ({ isPending: false }),
    getProjectWebhooksQuery: () => ({
        data: { data: [{ event_types: ['NewError'], id: 'webhook-id', url: 'https://example.com/listed' }], meta: {} },
        isLoading: false
    }),
    postWebhook: () => ({ mutateAsync: mocks.addWebhook })
}));

import { upgradeRequiredDialog } from '#features/billing/upgrade-required.svelte.ts';

import IntegrationsPage from './+page.svelte';

const connectSlack = () => userEvent.click(screen.getByRole('button', { name: /Connect Slack$/ }));
const changeSetting = () => userEvent.click(screen.getAllByRole('switch')[0]!);

async function addWebhook() {
    await userEvent.click(screen.getByRole('button', { name: 'Add Webhook' }));
    await fireEvent.input(await screen.findByLabelText('URL'), { target: { value: 'https://example.com/hook' } });
    await userEvent.click(screen.getAllByRole('checkbox')[0]!);
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Add Webhook' }));
}

async function removeSlack() {
    await userEvent.click(screen.getByRole('button', { name: /Remove Slack$/ }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Remove Slack' }));
}

const actions = [
    {
        act: connectSlack,
        connected: false,
        failure: 'Error connecting Slack integration. Please try again.',
        name: 'connecting Slack',
        request: [{ id: projectId }, 'slack-code'],
        send: mocks.addSlack,
        success: 'Successfully connected Slack integration.'
    },
    {
        act: changeSetting,
        connected: true,
        failure: 'Error updating Slack notification settings. Please try again.',
        name: 'changing a Slack setting',
        request: [{ id: projectId, integration: 'slack' }, expect.objectContaining({ report_new_errors: false })],
        send: mocks.saveSettings,
        success: 'Successfully updated Slack notification settings.'
    },
    {
        act: removeSlack,
        connected: true,
        failure: 'Error removing Slack integration. Please try again.',
        name: 'removing Slack',
        request: [{ id: projectId }],
        send: mocks.removeSlack,
        success: 'Successfully removed Slack integration.'
    },
    {
        act: addWebhook,
        connected: true,
        failure: 'Error adding webhook. Please try again.',
        name: 'adding a webhook',
        request: [
            expect.objectContaining({
                event_types: ['NewError'],
                organization_id: organizationId,
                project_id: projectId,
                url: 'https://example.com/hook'
            })
        ],
        send: mocks.addWebhook,
        success: 'Webhook added successfully'
    }
];

describe('Integrations page', () => {
    beforeEach(() => {
        mocks.slackAppId = 'slack-app-id';
        mocks.slackLogin.mockResolvedValue('slack-code');
        pageState.params = { projectId };
        organization = { has_premium_features: true };
        project = { has_slack_integration: true, organization_id: organizationId };
        upgradeRequiredDialog.reset();
    });

    afterEach(() => {
        cleanup();
        vi.resetAllMocks();
    });

    it.each(actions)('sends the request and confirms $name', async ({ act, connected, request, send, success }) => {
        // Arrange
        project!.has_slack_integration = connected;
        render(IntegrationsPage);

        // Act
        await act();

        // Assert
        await waitFor(() => expect(mocks.toast.success).toHaveBeenCalledExactlyOnceWith(success));
        expect(send).toHaveBeenCalledExactlyOnceWith(...request);
        expect(mocks.toast.error).not.toHaveBeenCalled();
    });

    it.each(actions)('reports a failure of $name', async ({ act, connected, failure, send }) => {
        // Arrange
        project!.has_slack_integration = connected;
        send.mockRejectedValue(new Error('Offline'));
        render(IntegrationsPage);

        // Act
        await act();

        // Assert
        await waitFor(() => expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith(failure));
        expect(mocks.toast.success).not.toHaveBeenCalled();
        expect(upgradeRequiredDialog.open).toBe(false);
    });

    it.each(
        actions
            .filter(({ send }) => send !== mocks.removeSlack && send !== mocks.addSlack)
            .flatMap((action) => [
                { ...action, name: `retries ${action.name}`, requests: 2, retryProjectId: projectId },
                { ...action, name: `does not retry ${action.name} in another project`, requests: 1, retryProjectId: 'other-project-id' }
            ])
            // A webhook names its project in the request, so it can be retried from any page.
            .filter(({ requests, send }) => send !== mocks.addWebhook || requests === 2)
    )('offers an upgrade and $name', async ({ act, connected, requests, retryProjectId, send }) => {
        // Arrange
        project!.has_slack_integration = connected;
        send.mockRejectedValueOnce(Object.assign(new ProblemDetails(), { status: 426, title: 'Please upgrade.' }));
        render(IntegrationsPage);
        await act();
        await waitFor(() => expect(upgradeRequiredDialog.open).toBe(true));

        // Act
        pageState.params = { projectId: retryProjectId };
        await upgradeRequiredDialog.retryCallback!();

        // Assert
        expect(upgradeRequiredDialog.organizationId).toBe(organizationId);
        expect(send).toHaveBeenCalledTimes(requests);
        expect(mocks.toast.error).not.toHaveBeenCalled();
    });

    it('offers an upgrade without a retry when connecting Slack reaches the plan limit', async () => {
        // Arrange
        project!.has_slack_integration = false;
        mocks.addSlack.mockRejectedValueOnce(Object.assign(new ProblemDetails(), { status: 426, title: 'Please upgrade.' }));
        render(IntegrationsPage);

        // Act
        await connectSlack();

        // Assert
        await waitFor(() => expect(upgradeRequiredDialog.open).toBe(true));
        expect(upgradeRequiredDialog.organizationId).toBe(organizationId);
        expect(upgradeRequiredDialog.retryCallback).toBeUndefined();
        expect(mocks.toast.error).not.toHaveBeenCalled();
    });

    it('offers an upgrade before the Slack login on the Free plan', async () => {
        // Arrange
        organization = { has_premium_features: false };
        project = { has_slack_integration: false, organization_id: '3'.repeat(24) };
        render(IntegrationsPage);

        // Act
        await connectSlack();

        // Assert
        expect(mocks.slackLogin).not.toHaveBeenCalled();
        expect(upgradeRequiredDialog.open).toBe(true);
        expect(upgradeRequiredDialog.organizationId).toBe('3'.repeat(24));
        expect(upgradeRequiredDialog.message).toBe('Please upgrade your plan to enable Slack integration.');
    });

    it.each([
        { connected: false, name: 'nothing about Slack without a Slack app', slackAppId: undefined, visible: [] },
        { connected: false, name: 'how to connect Slack', slackAppId: 'slack-app-id', visible: ['Connect Slack'] },
        { connected: true, name: 'how to remove Slack', slackAppId: 'slack-app-id', visible: ['Remove Slack'] }
    ])('shows the webhooks and $name', ({ connected, slackAppId, visible }) => {
        // Arrange
        mocks.slackAppId = slackAppId;
        project!.has_slack_integration = connected;

        // Act
        render(IntegrationsPage);

        // Assert
        expect(screen.queryAllByRole('button', { name: /Slack$/ }).map((button) => button.textContent?.trim())).toEqual(visible);
        expect(screen.queryAllByRole('switch')).toHaveLength(connected ? 5 : 0);
        expect(screen.getByText('https://example.com/listed')).toBeTruthy();
    });

    it('pauses the Slack settings only while the plan is known to be Free', () => {
        // Arrange
        const isPaused = () => screen.queryByText(/Notifications are paused/) !== null;
        organization = undefined;
        render(IntegrationsPage);
        const pausedBeforeLoading = isPaused();

        // Act
        flushSync(() => (organization = { has_premium_features: false }));
        const pausedOnFreePlan = isPaused();
        flushSync(() => (organization = { has_premium_features: true }));

        // Assert
        expect(pausedBeforeLoading).toBe(false);
        expect(pausedOnFreePlan).toBe(true);
        expect(isPaused()).toBe(false);
    });

    it('offers to upgrade the organization of the project', async () => {
        // Arrange
        organization = { has_premium_features: false };
        project!.organization_id = '3'.repeat(24);
        render(IntegrationsPage);

        // Act
        await userEvent.click(screen.getByText('Upgrade now'));

        // Assert
        expect(upgradeRequiredDialog.open).toBe(true);
        expect(upgradeRequiredDialog.organizationId).toBe('3'.repeat(24));
        expect(upgradeRequiredDialog.message).toBe('Please upgrade your plan to resume Slack notifications.');
    });
});
