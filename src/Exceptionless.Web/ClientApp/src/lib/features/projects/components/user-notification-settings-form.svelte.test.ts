import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { NotificationSettings } from '#features/projects/models.ts';

import UserNotificationSettingsForm from './user-notification-settings-form.svelte';

const mocks = vi.hoisted(() => ({ toast: { dismiss: vi.fn(), error: vi.fn() } }));

vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));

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
    const save = vi.fn<(settings: NotificationSettings) => Promise<void>>().mockResolvedValue();
    const upgrade = vi.fn();
    const { rerender } = render(UserNotificationSettingsForm, { hasPremiumFeatures: true, save, settings, upgrade, ...options });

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
        expect(save).toHaveBeenCalledExactlyOnceWith({ ...settings, [id]: !settings[id] });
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
        expect(save).toHaveBeenCalledExactlyOnceWith({ ...settings, report_new_errors: false, send_daily_summary: true });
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
        expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith(message);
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
