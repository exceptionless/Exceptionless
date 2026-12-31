import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { NotificationSettings } from '#features/projects/models.ts';

import IntegrationNotificationSettingsForm from './integration-notification-settings-form.svelte';

const mocks = vi.hoisted(() => ({ toast: { dismiss: vi.fn(), error: vi.fn() } }));

vi.mock('svelte-sonner', () => ({ toast: mocks.toast }));

const settings: NotificationSettings = {
    report_critical_errors: false,
    report_critical_events: true,
    report_event_regressions: true,
    report_new_errors: true,
    report_new_events: false,
    send_daily_summary: true
};
const switchIds = ['report_new_errors', 'report_critical_errors', 'report_event_regressions', 'report_new_events', 'report_critical_events'] as const;

function getSwitch(id: string) {
    return screen.getAllByRole<HTMLButtonElement>('switch').find((element) => element.id === id)!;
}

function getSwitchValues() {
    return Object.fromEntries(screen.queryAllByRole('switch').map((element) => [element.id, element.getAttribute('aria-checked') === 'true']));
}

function renderForm(initialSettings: NotificationSettings = settings, hasPremiumFeatures = true) {
    const save = vi.fn<(settings: NotificationSettings) => Promise<void>>().mockResolvedValue();
    const upgrade = vi.fn();
    const { rerender } = render(IntegrationNotificationSettingsForm, { hasPremiumFeatures, save, settings: initialSettings, upgrade });

    return { rerender, save, upgrade };
}

describe('IntegrationNotificationSettingsForm', () => {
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
        expect({ ...initialValues, send_daily_summary: true }).toEqual(settings);
        expect(save).toHaveBeenCalledExactlyOnceWith({ ...settings, [id]: !settings[id] });
    });

    it('saves several quick changes once', async () => {
        // Arrange
        const { save } = renderForm();

        // Act
        await fireEvent.click(getSwitch('report_new_errors'));
        await vi.advanceTimersByTimeAsync(499);
        await fireEvent.click(getSwitch('report_new_events'));
        await vi.advanceTimersByTimeAsync(499);
        const savesBeforeDelay = save.mock.calls.length;
        await vi.advanceTimersByTimeAsync(1);

        // Assert
        expect(savesBeforeDelay).toBe(0);
        expect(save).toHaveBeenCalledExactlyOnceWith({ ...settings, report_new_errors: false, report_new_events: true });
    });

    it('shows an error when saving fails and clears it on the next save', async () => {
        // Arrange
        const message = 'Error saving notification settings. Please try again.';
        const { save } = renderForm();
        save.mockRejectedValueOnce(new Error('Offline'));

        // Act
        await fireEvent.click(getSwitch('report_new_errors'));
        await vi.advanceTimersByTimeAsync(500);
        const failure = screen.queryByText(message);
        await fireEvent.click(getSwitch('report_new_errors'));
        await vi.advanceTimersByTimeAsync(500);

        // Assert
        expect(failure).not.toBeNull();
        expect(mocks.toast.error).toHaveBeenCalledExactlyOnceWith(message);
        expect(screen.queryByText(message)).toBeNull();
    });

    it.each([
        { hasPremiumFeatures: false, name: 'pauses notifications but keeps their values on the Free plan' },
        { hasPremiumFeatures: true, name: 'shows no notice on a paid plan' }
    ])('$name', ({ hasPremiumFeatures }) => {
        // Arrange
        const getDisabledIds = () => screen.getAllByRole<HTMLButtonElement>('switch').flatMap((element) => (element.disabled ? [element.id] : []));

        // Act
        renderForm(settings, hasPremiumFeatures);

        // Assert
        expect(getDisabledIds()).toEqual(hasPremiumFeatures ? [] : switchIds);
        expect({ ...getSwitchValues(), send_daily_summary: true }).toEqual(settings);
        expect(screen.queryByText(/Notifications are paused/) !== null).toBe(!hasPremiumFeatures);
    });

    it('offers an upgrade on the Free plan', async () => {
        // Arrange
        const { upgrade } = renderForm(settings, false);

        const button = screen.getByRole('button', { name: 'Upgrade now' });

        // Act
        button.focus();
        const focused = document.activeElement;
        await fireEvent.click(button);

        // Assert
        expect(focused).toBe(button);
        expect(upgrade).toHaveBeenCalledOnce();
    });

    it('shows no switches until the settings are loaded and treats missing values as off', async () => {
        // Arrange
        const { rerender } = renderForm({} as NotificationSettings);
        const valuesBeforeLoading = getSwitchValues();

        // Act
        await rerender({ settings: { send_daily_summary: false } as NotificationSettings });

        // Assert
        expect(valuesBeforeLoading).toEqual({});
        expect(getSwitchValues()).toEqual(Object.fromEntries(switchIds.map((id) => [id, false])));
    });
});
