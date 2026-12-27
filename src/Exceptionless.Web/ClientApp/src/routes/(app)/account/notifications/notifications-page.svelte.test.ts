import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { flushSync } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({ saveSettings: vi.fn() }));

const queryParams = $state({ project: 'first-project' });

vi.mock('#shared/query-params/index.ts', () => ({ createQueryParameters: () => queryParams }));

vi.mock('#features/users/api.svelte.ts', () => ({
    getMeQuery: () => ({ data: { email_notifications_enabled: true, id: 'user-id', is_email_address_verified: true }, isSuccess: true }),
    patchUser: () => ({ isPending: false }),
    resendVerificationEmail: () => ({ isPending: false })
}));

vi.mock('#features/projects/api.svelte.ts', () => ({
    getProjectsQuery: () => ({
        data: {
            data: ['first-project', 'second-project'].map((id) => ({ has_premium_features: true, id, name: id, organization_name: 'Organization' }))
        }
    }),
    getProjectUserNotificationSettings: ({ route }: { route: { id: string } }) => ({
        get data() {
            return { report_new_errors: route.id === 'second-project', send_daily_summary: false };
        }
    }),
    postProjectUserNotificationSettings: () => ({ mutateAsync: mocks.saveSettings })
}));

import NotificationsPage from './+page.svelte';

const switches = {
    report_critical_errors: false,
    report_critical_events: false,
    report_event_regressions: false,
    report_new_errors: false,
    report_new_events: false,
    send_daily_summary: false
};

function getDailySummarySwitch() {
    // The first switch turns all email notifications on or off.
    return screen.getAllByRole('switch')[1]!;
}

describe('Notifications page', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        mocks.saveSettings.mockResolvedValue(true);
        queryParams.project = 'first-project';
    });

    afterEach(() => {
        cleanup();
        vi.useRealTimers();
        vi.clearAllMocks();
    });

    it('saves each switch change to its own project when the project changes before the save starts', async () => {
        // Arrange
        render(NotificationsPage);

        // Act
        await fireEvent.click(getDailySummarySwitch());
        flushSync(() => (queryParams.project = 'second-project'));
        await fireEvent.click(getDailySummarySwitch());
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(mocks.saveSettings.mock.calls).toEqual([
            [{ projectId: 'first-project', settings: { ...switches, send_daily_summary: true } }],
            [{ projectId: 'second-project', settings: { ...switches, report_new_errors: true, send_daily_summary: true } }]
        ]);
    });

    it('saves a switch change when the user leaves the page before the save starts', async () => {
        // Arrange
        const { unmount } = render(NotificationsPage);

        // Act
        await fireEvent.click(getDailySummarySwitch());
        unmount();
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(mocks.saveSettings).toHaveBeenCalledExactlyOnceWith({ projectId: 'first-project', settings: { ...switches, send_daily_summary: true } });
    });
});
