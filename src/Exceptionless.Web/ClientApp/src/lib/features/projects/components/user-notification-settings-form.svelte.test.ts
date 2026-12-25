import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';

import type { NotificationSettings, RateNotification } from '#features/projects/models.ts';

import { RateNotificationEvents } from '#generated/api.ts';

import UserNotificationSettingsForm from './user-notification-settings-form.svelte';

const rule: RateNotification = { cooldown_minutes: 60, events: RateNotificationEvents.Errors, threshold: 100, window_minutes: 5 };
const otherRule: RateNotification = { cooldown_minutes: 1440, events: RateNotificationEvents.All, threshold: 5000, window_minutes: 30 };
const switches: NotificationSettings = {
    report_critical_errors: false,
    report_critical_events: false,
    report_event_regressions: false,
    report_new_errors: true,
    report_new_events: false,
    send_daily_summary: false
};

function areRuleChangesBlocked() {
    return screen.getAllByRole<HTMLButtonElement>('button', { name: /^(Add|Edit|Remove)/ }).every((button) => button.disabled);
}

/** Renders the form and, like the app, refreshes its settings after each save. */
function renderForm(
    rules: RateNotification[],
    { save: onSave, ...options }: { emailNotificationsEnabled?: boolean; hasPremiumFeatures?: boolean; save?: () => Promise<void> } = {}
) {
    let settings: NotificationSettings = { ...switches, rate_notifications: rules };
    const save = vi.fn(async (changes: NotificationSettings) => {
        await onSave?.();
        settings = { ...settings, ...changes };
        await rerender({ settings });
    });
    const { rerender } = render(UserNotificationSettingsForm, {
        hasPremiumFeatures: true,
        projectId: 'project-id',
        save,
        settings,
        upgrade: vi.fn(),
        ...options
    });

    return { rerender, save };
}

describe('UserNotificationSettingsForm', () => {
    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it('adds, edits, and removes rate notifications without changing the other settings', async () => {
        // Arrange
        const { save } = renderForm([rule, otherRule]);

        // Act
        await userEvent.click(screen.getByRole('button', { name: 'Add Rate Notification' }));
        await userEvent.clear(screen.getByLabelText('Threshold'));
        await userEvent.type(screen.getByLabelText('Threshold'), '250');
        await userEvent.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
        expect(save).toHaveBeenLastCalledWith({ ...switches, rate_notifications: [rule, otherRule, { ...rule, threshold: 250 }] });

        // Act
        await userEvent.click(screen.getByRole('button', { name: 'Edit 5,000 events in 30 minutes' }));
        await userEvent.clear(screen.getByLabelText('Threshold'));
        await userEvent.type(screen.getByLabelText('Threshold'), '9000');
        await userEvent.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
        expect(save).toHaveBeenLastCalledWith({ ...switches, rate_notifications: [rule, { ...otherRule, threshold: 9000 }, { ...rule, threshold: 250 }] });

        // Act
        await userEvent.click(screen.getByRole('button', { name: 'Remove 100 errors in 5 minutes' }));

        // Assert
        expect(save).toHaveBeenLastCalledWith({
            ...switches,
            rate_notifications: [
                { ...otherRule, threshold: 9000 },
                { ...rule, threshold: 250 }
            ]
        });
        expect(save).toHaveBeenCalledTimes(3);
        expect(document.activeElement).toBe(screen.getByRole('group', { name: 'Rate Notifications' }));
    });

    it.each([
        { change: 'Remove 100 errors in 5 minutes', name: 'removed' },
        { change: 'Add Rate Notification', name: 'added in a dialog that is then closed' }
    ])('blocks other rule changes while a rule is being $name', async ({ change }) => {
        // Arrange
        const pending = Promise.withResolvers<void>();
        renderForm([rule, otherRule], { save: () => pending.promise });

        // Act
        await userEvent.click(screen.getByRole('button', { name: change }));
        if (screen.queryByRole('alertdialog')) {
            await userEvent.click(screen.getByRole('button', { name: 'Save' }));
            await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
        }

        // Assert
        await waitFor(() => expect(areRuleChangesBlocked()).toBe(true));

        // Act
        pending.resolve();

        // Assert
        await waitFor(() => expect(areRuleChangesBlocked()).toBe(false));
    });

    it.each([
        { change: () => screen.getByRole('button', { name: 'Remove 100 errors in 5 minutes' }), changed: {}, name: 'a rule' },
        { change: () => screen.getAllByRole('switch')[0]!, changed: { send_daily_summary: true }, name: 'another switch' }
    ])('keeps a switch that changes while $name is being saved, and saves one change at a time', async ({ change, changed }) => {
        // Arrange
        vi.useFakeTimers();
        const pending = Promise.withResolvers<void>();
        const { save } = renderForm([rule], { save: () => pending.promise });
        await fireEvent.click(change());
        await vi.advanceTimersByTimeAsync(500);

        // Act
        await fireEvent.click(screen.getAllByRole('switch')[1]!);
        await vi.advanceTimersByTimeAsync(1000);

        // Assert
        expect(save).toHaveBeenCalledOnce();
        expect(areRuleChangesBlocked()).toBe(true);

        // Act
        pending.resolve();
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(save).toHaveBeenCalledTimes(2);
        expect(save).toHaveBeenLastCalledWith({ ...switches, ...changed, report_new_errors: false });
        expect(screen.getAllByRole('switch')[1]!.getAttribute('aria-checked')).toBe('false');
        expect(areRuleChangesBlocked()).toBe(false);
    });

    it('blocks rule changes while a switch change waits to be saved', async () => {
        // Arrange
        const { save } = renderForm([rule]);

        // Act
        await userEvent.click(screen.getAllByRole('switch')[0]!);

        // Assert
        expect(save).not.toHaveBeenCalled();
        expect(areRuleChangesBlocked()).toBe(true);
    });

    it('does not save a waiting switch change to another project', async () => {
        // Arrange
        vi.useFakeTimers();
        const { rerender, save } = renderForm([rule]);
        await fireEvent.click(screen.getAllByRole('switch')[0]!);

        // Act
        await rerender({ projectId: 'other-project-id', settings: { ...switches, report_new_errors: false } });
        await vi.advanceTimersByTimeAsync(1000);

        // Assert
        expect(save).not.toHaveBeenCalled();
        expect(screen.getAllByRole('switch').map((control) => control.getAttribute('aria-checked'))).not.toContain('true');
        expect(areRuleChangesBlocked()).toBe(false);
    });

    it('closes the dialog when the project changes, so a rule is not saved to another project', async () => {
        // Arrange
        const { rerender } = renderForm([rule]);
        await userEvent.click(screen.getByRole('button', { name: 'Edit 100 errors in 5 minutes' }));

        // Act
        await rerender({ projectId: 'other-project-id', settings: { ...switches, rate_notifications: [otherRule] } });

        // Assert
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
        expect(screen.getByRole('button', { name: 'Edit 5,000 events in 30 minutes' })).toBeTruthy();
    });

    it('keeps the dialog open with the entered values when saving fails', async () => {
        // Arrange
        renderForm([], { save: () => Promise.reject(new Error('Offline')) });

        // Act
        await userEvent.click(screen.getByRole('button', { name: 'Add Rate Notification' }));
        await userEvent.clear(screen.getByLabelText('Threshold'));
        await userEvent.type(screen.getByLabelText('Threshold'), '250');
        await userEvent.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        expect(await screen.findByText('An unexpected error occurred, please try again.')).toBeTruthy();
        expect((screen.getByLabelText('Threshold') as HTMLInputElement).value).toBe('250');
    });

    it('does not send the rules when a switch changes, so rules saved in another tab are kept', async () => {
        // Arrange
        const { save } = renderForm([rule]);

        // Act
        await userEvent.click(screen.getAllByRole('switch')[0]!);

        // Assert
        await waitFor(() => expect(save).toHaveBeenCalledExactlyOnceWith({ ...switches, send_daily_summary: true }));
    });

    it.each([
        { name: 'on a plan without notifications', options: { hasPremiumFeatures: false } },
        { name: 'when emails are turned off', options: { emailNotificationsEnabled: false } }
    ])('only allows removing rules $name', async ({ options }) => {
        // Arrange
        const { save } = renderForm([rule], options);

        // Act
        await userEvent.click(screen.getByRole('button', { name: 'Remove 100 errors in 5 minutes' }));

        // Assert
        expect(save).toHaveBeenCalledExactlyOnceWith({ ...switches, rate_notifications: [] });
        expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Add Rate Notification' }).disabled).toBe(true);
    });

    it('does not offer an eleventh rule', () => {
        // Arrange
        const rules = Array.from({ length: 10 }, (_, index) => ({ ...rule, threshold: index + 1 }));

        // Act
        renderForm(rules);

        // Assert
        expect(screen.queryByRole('button', { name: 'Add Rate Notification' })).toBeNull();
        expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Edit 1 error in 5 minutes' }).disabled).toBe(false);
    });

    it('does not show the error of a failed save on another project', async () => {
        // Arrange
        vi.useFakeTimers();
        const pending = Promise.withResolvers<void>();
        const { rerender } = renderForm([rule], { save: vi.fn().mockRejectedValueOnce(new Error('Offline')).mockReturnValueOnce(pending.promise) });
        const message = 'Error saving notification settings. Please try again.';
        await fireEvent.click(screen.getAllByRole('switch')[0]!);
        await vi.advanceTimersByTimeAsync(500);
        const isShownOnSameProject = screen.queryByText(message) !== null;

        // Act
        await rerender({ projectId: 'other-project-id' });
        const isShownAfterSwitching = screen.queryByText(message) !== null;
        await fireEvent.click(screen.getAllByRole('switch')[0]!);
        await vi.advanceTimersByTimeAsync(500);
        await rerender({ projectId: 'project-id' });
        pending.reject(new Error('Offline'));
        await vi.advanceTimersByTimeAsync(0);

        // Assert
        expect(isShownOnSameProject).toBe(true);
        expect(isShownAfterSwitching).toBe(false);
        expect(screen.queryByText(message)).toBeNull();
    });
});
