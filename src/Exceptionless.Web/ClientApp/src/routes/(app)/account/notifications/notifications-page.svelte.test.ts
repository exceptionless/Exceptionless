import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { flushSync } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({
    resendVerificationEmail: vi.fn(),
    saveSettings: vi.fn(),
    showUpgradeDialog: vi.fn(),
    toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() },
    updateUser: vi.fn()
}));

interface TestRequest {
    route: { id?: string; userId?: string };
}

interface TestUser {
    email_notifications_enabled: boolean;
    id: string;
    is_email_address_verified: boolean;
}

const user: TestUser = { email_notifications_enabled: true, id: 'user-id', is_email_address_verified: true };
const projects = [
    { has_premium_features: true, id: 'zebra', name: 'Zebra', organization_id: 'acme-id', organization_name: 'Acme' },
    { has_premium_features: false, id: 'other', name: 'Other', organization_id: 'beta-id', organization_name: 'Beta' },
    { has_premium_features: true, id: 'apple', name: 'Apple', organization_id: 'acme-id', organization_name: 'Acme' }
];
const pendingSaves = $state<Record<string, number>>({});
const queryParams = $state({ project: '' });
let me = $state<TestUser>();
let loadedProjects = $state<typeof projects>();

vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));
vi.mock('#shared/query-params/index.ts', () => ({ createQueryParameters: () => queryParams }));
vi.mock('#features/billing/upgrade-required.svelte.ts', () => ({ showUpgradeDialog: mocks.showUpgradeDialog }));
vi.mock('#features/users/api.svelte.ts', () => ({
    getMeQuery: () => ({
        get data() {
            return me;
        },
        get isSuccess() {
            return !!me;
        }
    }),
    patchUser: ({ route }: TestRequest) => ({ isPending: false, mutateAsync: (changes: unknown) => mocks.updateUser({ ...route }, changes) }),
    resendVerificationEmail: ({ route }: TestRequest) => ({ mutateAsync: () => mocks.resendVerificationEmail({ ...route }) })
}));
vi.mock('#features/projects/api.svelte.ts', () => ({
    getPendingProjectUserNotificationSettingsSaves: ({ route }: TestRequest) => ({
        get current() {
            return pendingSaves[route.id!] ?? 0;
        }
    }),
    getProjectsQuery: () => ({
        get data() {
            return loadedProjects && { data: loadedProjects };
        }
    }),
    getProjectUserNotificationSettings: ({ route }: TestRequest) => ({
        get data() {
            return { report_new_errors: route.id === 'apple' && route.userId === 'user-id', send_daily_summary: false };
        }
    }),
    postProjectUserNotificationSettings: ({ route }: TestRequest) => ({
        mutateAsync: (settings: unknown) => mocks.saveSettings({ ...route }, settings)
    })
}));

import NotificationsPage from './+page.svelte';

const allOff = {
    report_critical_errors: false,
    report_critical_events: false,
    report_event_regressions: false,
    report_new_errors: false,
    report_new_events: false,
    send_daily_summary: false
};

/** The first switch turns all emails on or off. The others belong to the selected project. */
function getSwitches() {
    return screen.getAllByRole<HTMLButtonElement>('switch');
}

describe('Notifications page', () => {
    beforeEach(() => {
        vi.useFakeTimers({ shouldAdvanceTime: true });
        me = user;
        loadedProjects = projects;
        queryParams.project = '';
    });

    afterEach(() => {
        cleanup();
        vi.useRealTimers();
        vi.resetAllMocks();
    });

    it.each([
        {
            index: 0,
            message: 'Email notification preference saved.',
            name: 'the email switch',
            request: [{ id: 'user-id' }, { email_notifications_enabled: false }],
            save: mocks.updateUser,
            succeeds: true
        },
        {
            index: 0,
            message: 'An error occurred while saving your email notification preferences.',
            name: 'the email switch',
            request: [{ id: 'user-id' }, { email_notifications_enabled: false }],
            save: mocks.updateUser,
            succeeds: false
        },
        {
            index: 1,
            message: 'Project notification preference saved.',
            name: 'a project switch',
            request: [{ userId: 'user-id' }, { projectId: 'apple', settings: expect.objectContaining({ report_new_errors: true, send_daily_summary: true }) }],
            save: mocks.saveSettings,
            succeeds: true
        },
        {
            index: 1,
            message: 'An error occurred while saving your project notification preferences.',
            name: 'a project switch',
            request: [{ userId: 'user-id' }, { projectId: 'apple', settings: expect.objectContaining({ report_new_errors: true, send_daily_summary: true }) }],
            save: mocks.saveSettings,
            succeeds: false
        }
    ])('saves $name and shows the result (succeeds: $succeeds)', async ({ index, message, request, save, succeeds }) => {
        // Arrange
        queryParams.project = 'apple';
        save.mockImplementation(() => (succeeds ? Promise.resolve(true) : Promise.reject(new Error('Offline'))));
        render(NotificationsPage);

        // Act
        await fireEvent.click(getSwitches()[index]!);
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(save).toHaveBeenCalledExactlyOnceWith(...request);
        expect(mocks.toast.success.mock.calls).toEqual(succeeds ? [[message]] : []);
        expect(mocks.toast.error.mock.calls).toEqual(succeeds ? [] : [[message]]);
    });

    it.each([
        { errors: [], name: 'confirms', response: () => Promise.resolve(), successes: [['Please check your inbox for the verification email.']] },
        {
            errors: [['Error sending verification email. Please try again.']],
            name: 'reports a failure',
            response: () => Promise.reject(new Error('Offline')),
            successes: []
        }
    ])('resends the verification email to an unverified user and $name', async ({ errors, response, successes }) => {
        // Arrange
        me = { ...user, is_email_address_verified: false };
        mocks.resendVerificationEmail.mockImplementation(response);
        render(NotificationsPage);

        // Act
        await fireEvent.click(screen.getByText('Resend verification email.'));
        await vi.advanceTimersByTimeAsync(0);

        // Assert
        expect(mocks.resendVerificationEmail).toHaveBeenCalledExactlyOnceWith({ id: 'user-id' });
        expect(mocks.toast.success.mock.calls).toEqual(successes);
        expect(mocks.toast.error.mock.calls).toEqual(errors);
    });

    it.each([
        { emailsDisabled: false, me: user, name: 'nothing to a verified user with emails on', resend: false },
        { emailsDisabled: true, me: { ...user, email_notifications_enabled: false }, name: 'that emails are off', resend: false },
        { emailsDisabled: true, me: { ...user, is_email_address_verified: false }, name: 'how to verify the email address', resend: true }
    ])('tells $name', ({ emailsDisabled, me: currentUser, resend }) => {
        // Arrange
        me = currentUser;

        // Act
        render(NotificationsPage);

        // Assert
        expect(screen.queryByText('Email notifications are currently disabled') !== null).toBe(emailsDisabled);
        expect(screen.queryByText('Resend verification email.') !== null).toBe(resend);
        expect(screen.queryByText('Requires verification') !== null).toBe(resend);
    });

    it('shows the switches once the user and the projects are loaded', () => {
        // Arrange
        me = undefined;
        loadedProjects = undefined;
        render(NotificationsPage);
        const switchesBeforeLoading = screen.queryAllByRole('switch').length;

        // Act
        flushSync(() => {
            me = user;
            loadedProjects = projects;
        });

        // Assert
        expect(switchesBeforeLoading).toBe(0);
        expect(getSwitches()).toHaveLength(7);
    });

    it.each([
        { name: 'the project in the address', project: 'apple', selected: 'Apple' },
        { name: 'the first project when the address has an unknown one', project: 'unknown', selected: 'Zebra' }
    ])('selects $name', ({ project, selected }) => {
        // Arrange
        queryParams.project = project;

        // Act
        render(NotificationsPage);

        // Assert
        expect(screen.getByRole('combobox', { name: 'Project' }).textContent?.trim()).toBe(selected);
    });

    it('lists projects by organization and name and puts the chosen one in the address', async () => {
        // Arrange
        const userEvents = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
        render(NotificationsPage);

        // Act
        await userEvents.click(screen.getByRole('combobox', { name: 'Project' }));
        const options = screen.getAllByRole('option').map((option) => option.textContent?.trim());
        await userEvents.click(screen.getByRole('option', { name: 'Other' }));

        // Assert
        expect(options).toEqual(['Apple', 'Zebra', 'Other']);
        expect(queryParams.project).toBe('other');
    });

    it('offers to upgrade the organization of the selected project', async () => {
        // Arrange
        queryParams.project = 'other';
        render(NotificationsPage);

        // Act
        await fireEvent.click(screen.getByText('Upgrade now'));

        // Assert
        expect(mocks.showUpgradeDialog).toHaveBeenCalledExactlyOnceWith('beta-id', 'Please upgrade your plan to enable occurrence level notifications.');
    });

    it('saves each switch change to its own project when the project changes before the save starts', async () => {
        // Arrange
        queryParams.project = 'zebra';
        render(NotificationsPage);

        // Act
        await fireEvent.click(getSwitches()[1]!);
        flushSync(() => (queryParams.project = 'apple'));
        await fireEvent.click(getSwitches()[1]!);
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(mocks.saveSettings.mock.calls).toEqual([
            [{ userId: 'user-id' }, { projectId: 'zebra', settings: { ...allOff, send_daily_summary: true } }],
            [{ userId: 'user-id' }, { projectId: 'apple', settings: { ...allOff, report_new_errors: true, send_daily_summary: true } }]
        ]);
    });

    it('blocks changes to a project until a save that started before the user switched projects finishes', async () => {
        // Arrange
        queryParams.project = 'zebra';
        const areChangesBlocked = () =>
            getSwitches()[1]!.hasAttribute('disabled') && screen.getByRole<HTMLButtonElement>('button', { name: 'Add Rate Notification' }).disabled;
        pendingSaves.zebra = 1;
        render(NotificationsPage);
        flushSync(() => (queryParams.project = 'apple'));
        const isOtherProjectBlocked = areChangesBlocked();

        // Act
        flushSync(() => (queryParams.project = 'zebra'));
        const isBlockedWhileSaving = areChangesBlocked();
        flushSync(() => (pendingSaves.zebra = 0));

        // Assert
        expect(isOtherProjectBlocked).toBe(false);
        expect(isBlockedWhileSaving).toBe(true);
        expect(areChangesBlocked()).toBe(false);
    });

    it('saves a switch change when the user leaves the page before the save starts', async () => {
        // Arrange
        queryParams.project = 'zebra';
        const { unmount } = render(NotificationsPage);

        // Act
        await fireEvent.click(getSwitches()[1]!);
        unmount();

        // Assert
        expect(mocks.saveSettings).toHaveBeenCalledExactlyOnceWith(
            { userId: 'user-id' },
            { projectId: 'zebra', settings: { ...allOff, send_daily_summary: true } }
        );
    });
});
