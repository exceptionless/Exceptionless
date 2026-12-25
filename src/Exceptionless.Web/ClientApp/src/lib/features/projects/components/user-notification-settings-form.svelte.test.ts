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

function getEnabledControls() {
    const countEnabled = (controls: HTMLButtonElement[]) => controls.filter((control) => !control.disabled).length;

    return {
        rules: countEnabled(screen.getAllByRole('button', { name: /^(Add|Edit|Remove)/ })),
        switches: countEnabled(screen.getAllByRole('switch'))
    };
}

function renderForm(rules: RateNotification[], options: { hasPremiumFeatures?: boolean; save?: (settings: NotificationSettings) => Promise<void> } = {}) {
    const save = vi.fn(options.save ?? (() => Promise.resolve()));
    render(UserNotificationSettingsForm, {
        hasPremiumFeatures: options.hasPremiumFeatures ?? true,
        save,
        settings: { ...switches, rate_notifications: rules },
        upgrade: vi.fn()
    });

    return save;
}

describe('UserNotificationSettingsForm', () => {
    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it('adds, edits, and removes rate notifications without changing the other settings', async () => {
        // Arrange
        const save = renderForm([rule, otherRule]);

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
        expect(save).toHaveBeenLastCalledWith({ ...switches, rate_notifications: [rule, { ...otherRule, threshold: 9000 }] });

        // Act
        await userEvent.click(screen.getByRole('button', { name: 'Remove 100 errors in 5 minutes' }));

        // Assert
        expect(save).toHaveBeenLastCalledWith({ ...switches, rate_notifications: [otherRule] });
        expect(save).toHaveBeenCalledTimes(3);
    });

    it.each([
        { change: 'Remove 100 errors in 5 minutes', name: 'removed' },
        { change: 'Add Rate Notification', name: 'added in a dialog that is then closed' }
    ])('blocks every other change while a rule is being $name', async ({ change }) => {
        // Arrange
        const pending = Promise.withResolvers<void>();
        renderForm([rule], { save: () => pending.promise });

        // Act
        await userEvent.click(screen.getByRole('button', { name: change }));
        if (screen.queryByRole('alertdialog')) {
            await userEvent.click(screen.getByRole('button', { name: 'Save' }));
            await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
        }

        // Assert
        await waitFor(() => expect(getEnabledControls()).toEqual({ rules: 0, switches: 0 }));

        // Act
        pending.resolve();

        // Assert
        await waitFor(() => expect(getEnabledControls()).toEqual({ rules: 3, switches: 6 }));
    });

    it('blocks rule changes until every switch change is saved, one save at a time', async () => {
        // Arrange
        vi.useFakeTimers();
        const pending = Promise.withResolvers<void>();
        const save = renderForm([rule], { save: () => pending.promise });
        const [dailySummary, newErrors] = screen.getAllByRole('switch');

        // Act
        await fireEvent.click(dailySummary!);

        // Assert
        expect(save).not.toHaveBeenCalled();
        expect(getEnabledControls()).toEqual({ rules: 0, switches: 6 });

        // Act
        await vi.advanceTimersByTimeAsync(500);
        await fireEvent.click(newErrors!);
        await vi.advanceTimersByTimeAsync(1000);

        // Assert
        expect(save).toHaveBeenCalledOnce();
        expect(getEnabledControls()).toEqual({ rules: 0, switches: 6 });

        // Act
        pending.resolve();
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(save).toHaveBeenCalledTimes(2);
        expect(save).toHaveBeenLastCalledWith({ ...switches, report_new_errors: false, send_daily_summary: true });
        expect(getEnabledControls()).toEqual({ rules: 3, switches: 6 });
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
        const save = renderForm([rule]);

        // Act
        await userEvent.click(screen.getAllByRole('switch')[0]!);

        // Assert
        await waitFor(() => expect(save).toHaveBeenCalledExactlyOnceWith({ ...switches, send_daily_summary: true }));
    });

    it.each([
        { canAdd: false, hasPremiumFeatures: false, name: 'disables the rules on a plan without notifications', rules: [rule] },
        { canAdd: undefined, hasPremiumFeatures: true, name: 'does not offer an eleventh rule', rules: Array.from({ length: 10 }, () => rule) }
    ])('$name', ({ canAdd, hasPremiumFeatures, rules }) => {
        // Act
        renderForm(rules, { hasPremiumFeatures });

        // Assert
        const add = screen.queryByRole<HTMLButtonElement>('button', { name: 'Add Rate Notification' });
        const [edit] = screen.getAllByRole<HTMLButtonElement>('button', { name: 'Edit 100 errors in 5 minutes' });
        expect(add ? !add.disabled : undefined).toBe(canAdd);
        expect(edit?.disabled).toBe(!hasPremiumFeatures);
    });
});
