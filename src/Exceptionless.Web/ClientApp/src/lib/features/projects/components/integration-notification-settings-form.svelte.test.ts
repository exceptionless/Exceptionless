import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, describe, expect, it, vi } from 'vitest';

import type { NotificationSettings } from '#features/projects/models.ts';

import IntegrationNotificationSettingsForm from './integration-notification-settings-form.svelte';

const settings: NotificationSettings = {
    report_critical_errors: false,
    report_critical_events: true,
    report_event_regressions: true,
    report_new_errors: true,
    report_new_events: false,
    send_daily_summary: false
};

function renderForm(hasPremiumFeatures: boolean) {
    const upgrade = vi.fn();
    render(IntegrationNotificationSettingsForm, { hasPremiumFeatures, save: vi.fn().mockResolvedValue(undefined), settings, upgrade });

    return { upgrade };
}

describe('IntegrationNotificationSettingsForm', () => {
    afterEach(cleanup);

    it.each([
        { hasPremiumFeatures: false, name: 'keeps the values but disables every switch on the Free plan' },
        { hasPremiumFeatures: true, name: 'enables every switch and shows no notice on a paid plan' }
    ])('$name', ({ hasPremiumFeatures }) => {
        // Arrange
        const getSwitches = () => screen.getAllByRole<HTMLButtonElement>('switch');

        // Act
        renderForm(hasPremiumFeatures);

        // Assert
        expect(getSwitches().map((element) => element.disabled)).toEqual(Array.from({ length: 5 }, () => !hasPremiumFeatures));
        expect(getSwitches().map((element) => element.getAttribute('aria-checked') === 'true')).toEqual([true, false, true, false, true]);
        expect(screen.queryByText('Upgrade now') !== null).toBe(!hasPremiumFeatures);
    });

    it('offers an upgrade on the Free plan', async () => {
        // Arrange
        const { upgrade } = renderForm(false);

        // Act
        await fireEvent.click(screen.getByText('Upgrade now'));

        // Assert
        expect(upgrade).toHaveBeenCalledOnce();
    });
});
