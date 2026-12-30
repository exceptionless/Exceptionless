import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { NotificationSettings, RateNotification } from '#features/projects/models.ts';

import { RateNotificationEvents } from '#generated/api.ts';

import UserNotificationSettingsForm from './user-notification-settings-form.svelte';

const settings: NotificationSettings = {
    report_critical_errors: false,
    report_critical_events: true,
    report_event_regressions: true,
    report_new_errors: true,
    report_new_events: false,
    send_daily_summary: false
};
const switchIds = [
    'send_daily_summary',
    'report_new_errors',
    'report_critical_errors',
    'report_event_regressions',
    'report_new_events',
    'report_critical_events'
] as const;

function getSwitch(id: string) {
    return screen.getAllByRole<HTMLButtonElement>('switch').find((element) => element.id === id)!;
}

function getSwitchValues() {
    return Object.fromEntries(screen.getAllByRole('switch').map((element) => [element.id, element.getAttribute('aria-checked') === 'true']));
}

function renderForm(options: { emailNotificationsEnabled?: boolean; hasPremiumFeatures?: boolean; settings?: NotificationSettings } = {}) {
    const save = vi.fn<(projectId: string, settings: NotificationSettings) => Promise<void>>().mockResolvedValue();
    const upgrade = vi.fn();
    const { rerender } = render(UserNotificationSettingsForm, { hasPremiumFeatures: true, projectId: 'project-id', save, settings, upgrade, ...options });

    return { rerender, save, upgrade };
}

describe('UserNotificationSettingsForm switches', () => {
    beforeEach(() => {
        vi.useFakeTimers();
    });

    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it.each(switchIds)('shows the saved settings and saves all of them when %s changes', async (id) => {
        // Arrange
        const { save } = renderForm();
        const initialValues = getSwitchValues();

        // Act
        await fireEvent.click(getSwitch(id));
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(initialValues).toEqual(settings);
        expect(save).toHaveBeenCalledExactlyOnceWith('project-id', { ...settings, [id]: !settings[id] });
    });

    it('saves several quick changes once', async () => {
        // Arrange
        const { save } = renderForm();

        // Act
        await fireEvent.click(getSwitch('send_daily_summary'));
        await vi.advanceTimersByTimeAsync(499);
        await fireEvent.click(getSwitch('report_new_errors'));
        await vi.advanceTimersByTimeAsync(499);
        const savesBeforeDelay = save.mock.calls.length;
        await vi.advanceTimersByTimeAsync(1);

        // Assert
        expect(savesBeforeDelay).toBe(0);
        expect(save).toHaveBeenCalledExactlyOnceWith('project-id', { ...settings, report_new_errors: false, send_daily_summary: true });
    });

    it('shows an error when saving fails and clears it on the next save', async () => {
        // Arrange
        const message = 'Error saving notification settings. Please try again.';
        const { save } = renderForm();
        save.mockRejectedValueOnce(new Error('Offline'));

        // Act
        await fireEvent.click(getSwitch('send_daily_summary'));
        await vi.advanceTimersByTimeAsync(500);
        const failure = screen.queryByText(message);
        await fireEvent.click(getSwitch('send_daily_summary'));
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(failure).not.toBeNull();
        expect(screen.queryByText(message)).toBeNull();
    });

    it('shows the settings of another project and treats missing values as off', async () => {
        // Arrange
        const { rerender } = renderForm();

        // Act
        await rerender({ settings: { send_daily_summary: true } as NotificationSettings });

        // Assert
        expect(getSwitchValues()).toEqual({ ...Object.fromEntries(switchIds.map((id) => [id, false])), send_daily_summary: true });
    });

    it.each([
        { disabled: [], name: 'nothing by default', options: {} },
        { disabled: switchIds, name: 'every switch when emails are turned off', options: { emailNotificationsEnabled: false } },
        { disabled: switchIds.slice(1), name: 'the event switches on a plan without notifications', options: { hasPremiumFeatures: false } }
    ])('disables $name', ({ disabled, options }) => {
        // Arrange
        const getDisabledIds = () =>
            screen
                .getAllByRole<HTMLButtonElement>('switch')
                .filter((element) => element.disabled)
                .map((element) => element.id);

        // Act
        renderForm(options);

        // Assert
        expect(getDisabledIds()).toEqual(disabled);
    });

    it('offers an upgrade on a plan without notifications', async () => {
        // Arrange
        const { upgrade } = renderForm({ hasPremiumFeatures: false });

        // Act
        await fireEvent.click(screen.getByText('Upgrade now'));

        // Assert
        expect(upgrade).toHaveBeenCalledOnce();
    });

    it.each([
        { initialSettings: undefined, name: 'the settings are loaded' },
        { initialSettings: {} as NotificationSettings, name: 'the settings have values' }
    ])('shows no switches until $name', async ({ initialSettings }) => {
        // Arrange
        const { rerender } = renderForm({ settings: initialSettings });
        const switchesBeforeLoading = screen.queryAllByRole('switch').length;

        // Act
        await rerender({ settings });

        // Assert
        expect(switchesBeforeLoading).toBe(0);
        expect(getSwitchValues()).toEqual(settings);
    });
});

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
function renderFormWithRules(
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
        save: (_projectId: string, changes: NotificationSettings) => save(changes),
        settings,
        upgrade: vi.fn(),
        ...options
    });

    return { rerender, save };
}

describe('UserNotificationSettingsForm rate notifications', () => {
    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it.each([
        { button: 'Add Rate Notification', name: 'adds a rule', rules: [rule, otherRule, { ...rule, threshold: 250 }] },
        { button: 'Edit 5,000 events in 30 minutes', name: 'edits a rule', rules: [rule, { ...otherRule, threshold: 250 }] }
    ])('$name without changing the other settings', async ({ button, rules }) => {
        // Arrange
        const { save } = renderFormWithRules([rule, otherRule]);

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
        const { save } = renderFormWithRules([rule, otherRule]);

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
        const { save } = renderFormWithRules([rule, otherRule], { save: () => new Promise(() => {}) });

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
        const { save } = renderFormWithRules([rule], { save: () => pending.promise });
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

    it('keeps a switch that is being saved when a refresh brings back the old settings', async () => {
        // Arrange
        vi.useFakeTimers();
        const pending = Promise.withResolvers<void>();
        const { rerender, save } = renderFormWithRules([rule], { save: () => pending.promise });
        await fireEvent.click(screen.getAllByRole('switch')[0]!);
        await vi.advanceTimersByTimeAsync(500);

        // Act
        await rerender({ settings: { ...switches, rate_notifications: [rule] } });
        await fireEvent.click(screen.getAllByRole('switch')[1]!);
        pending.resolve();
        await vi.advanceTimersByTimeAsync(1000);

        // Assert
        expect(save).toHaveBeenCalledTimes(2);
        expect(save).toHaveBeenLastCalledWith({ ...switches, report_new_errors: false, send_daily_summary: true });
    });

    it('blocks rule changes while a switch change waits to be saved', async () => {
        // Arrange
        const { save } = renderFormWithRules([rule]);

        // Act
        await userEvent.click(screen.getAllByRole('switch')[0]!);

        // Assert
        expect(save).not.toHaveBeenCalled();
        expect(areRuleChangesBlocked()).toBe(true);
    });

    it('keeps the dialog open with the entered values when saving fails', async () => {
        // Arrange
        renderFormWithRules([], { save: () => Promise.reject(new Error('Offline')) });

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
        const { save } = renderFormWithRules([rule]);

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
        const { save } = renderFormWithRules([rule], options);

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
        renderFormWithRules(rules);

        // Assert
        expect(screen.queryByRole('button', { name: 'Add Rate Notification' })).toBeNull();
        expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Edit 1 error in 5 minutes' }).disabled).toBe(false);
    });
});
