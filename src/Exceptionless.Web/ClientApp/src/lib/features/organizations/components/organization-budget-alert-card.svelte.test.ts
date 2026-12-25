import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { OrganizationBudgetAlertSettings, ViewOrganization } from '#generated/api.ts';

const mutateAsync = vi.hoisted(() => vi.fn());

vi.mock('#features/organizations/api.svelte.ts', () => ({ patchOrganization: () => ({ mutateAsync }) }));
vi.mock('svelte-sonner', () => ({ toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() } }));

import OrganizationBudgetAlertCard from './organization-budget-alert-card.svelte';

function organizationWith(budget_alert_settings: OrganizationBudgetAlertSettings) {
    return { budget_alert_settings, id: 'organization-id' } as ViewOrganization;
}

describe('OrganizationBudgetAlertCard', () => {
    beforeEach(() => {
        mutateAsync.mockReset();
        mutateAsync.mockResolvedValue(undefined);
    });

    afterEach(cleanup);

    it('keeps unsaved edits when the organization refreshes, then follows changes made elsewhere after a save', async () => {
        // Arrange
        const { rerender } = render(OrganizationBudgetAlertCard, { organization: organizationWith({ enabled: true, thresholds: [50] }) });
        const input = screen.getByLabelText<HTMLInputElement>('Threshold percentages');
        await fireEvent.input(input, { target: { value: '90, 10' } });

        // Act
        await rerender({ organization: organizationWith({ enabled: false, thresholds: [77] }) });

        // Assert
        expect(input.value).toBe('90, 10');
        expect(screen.getByRole('switch').getAttribute('aria-checked')).toBe('true');

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Save budget alerts' }));
        await rerender({ organization: organizationWith({ enabled: true, thresholds: [10, 90] }) });

        // Assert
        await waitFor(() => expect(input.value).toBe('10, 90'));
        expect(mutateAsync).toHaveBeenCalledExactlyOnceWith({ budget_alert_settings: { enabled: true, thresholds: [10, 90] } });

        // Act
        await rerender({ organization: organizationWith({ enabled: false, thresholds: [40] }) });

        // Assert
        await waitFor(() => expect(input.value).toBe('40'));
        expect(screen.getByRole('switch').getAttribute('aria-checked')).toBe('false');
    });
});
