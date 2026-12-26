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

async function enterThreshold(threshold: string) {
    await userEvent.clear(screen.getByLabelText('Threshold'));
    await userEvent.type(screen.getByLabelText('Threshold'), threshold);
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
    const { rerender, unmount } = render(UserNotificationSettingsForm, {
        hasPremiumFeatures: true,
        save,
        settings,
        upgrade: vi.fn(),
        ...options
    });

    return { save, unmount };
}

describe('UserNotificationSettingsForm', () => {
    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it.each([
        { button: 'Add Rate Notification', name: 'adds a rule', rules: [rule, otherRule, { ...rule, threshold: 250 }] },
        { button: 'Edit 5,000 events in 30 minutes', name: 'edits a rule', rules: [rule, { ...otherRule, threshold: 250 }] }
    ])('$name without changing the other settings', async ({ button, rules }) => {
        // Arrange
        const { save } = renderForm([rule, otherRule]);

        // Act
        await userEvent.click(screen.getByRole('button', { name: button }));
        await enterThreshold('250');
        await userEvent.click(screen.getByRole('button', { name: 'Save' }));

        // Assert
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
        expect(save).toHaveBeenCalledExactlyOnceWith({ ...switches, rate_notifications: rules });
        expect(areRuleChangesBlocked()).toBe(false);
    });

    it('removes a rule and keeps the keyboard focus in the section', async () => {
        // Arrange
        const { save } = renderForm([rule, otherRule]);

        // Act
        await userEvent.click(screen.getByRole('button', { name: 'Remove 100 errors in 5 minutes' }));

        // Assert
        expect(save).toHaveBeenCalledExactlyOnceWith({ ...switches, rate_notifications: [otherRule] });
        expect(document.activeElement).toBe(screen.getByRole('group', { name: 'Rate Notifications' }));
    });

    it.each([
        { clicks: ['Remove 100 errors in 5 minutes'], name: 'removed' },
        { clicks: ['Add Rate Notification', 'Save', 'Save', 'Cancel'], name: 'added in a dialog that is then closed' }
    ])('saves once and blocks other rule changes while a rule is being $name', async ({ clicks }) => {
        // Arrange
        const { save } = renderForm([rule, otherRule], { save: () => new Promise(() => {}) });

        // Act
        for (const name of clicks) {
            await userEvent.click(screen.getByRole('button', { name }));
        }

        // Assert
        await waitFor(() => expect(areRuleChangesBlocked()).toBe(true));
        expect(save).toHaveBeenCalledOnce();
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
        const savesWhilePending = save.mock.calls.length;
        pending.resolve();
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(savesWhilePending).toBe(1);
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
        const { save, unmount } = renderForm([rule]);
        await fireEvent.click(screen.getAllByRole('switch')[0]!);

        // Act
        unmount();
        await vi.advanceTimersByTimeAsync(1000);

        // Assert
        expect(save).not.toHaveBeenCalled();
    });

    it('keeps the dialog open with the entered values when saving fails', async () => {
        // Arrange
        renderForm([], { save: () => Promise.reject(new Error('Offline')) });

        // Act
        await userEvent.click(screen.getByRole('button', { name: 'Add Rate Notification' }));
        await enterThreshold('250');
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
});
