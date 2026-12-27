import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { ViewOrganization } from '#generated/api.ts';

const mutateAsync = vi.hoisted(() => vi.fn());

vi.mock('#features/organizations/api.svelte.ts', () => ({ patchOrganization: () => ({ mutateAsync }) }));
vi.mock('svelte-sonner', () => ({ toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() } }));

import OrganizationBudgetAlertCard from './organization-budget-alert-card.svelte';

function organizationWith(budget_alert_thresholds: number[]) {
    return { budget_alert_thresholds, id: 'organization-id' } as ViewOrganization;
}

describe('OrganizationBudgetAlertCard', () => {
    beforeEach(() => {
        mutateAsync.mockReset();
        mutateAsync.mockResolvedValue(undefined);
    });

    afterEach(cleanup);

    it('turns alerts off when the thresholds are cleared', async () => {
        // Arrange
        render(OrganizationBudgetAlertCard, { organization: organizationWith([50, 80]) });
        const input = screen.getByLabelText<HTMLInputElement>('Threshold percentages');

        // Act
        await fireEvent.input(input, { target: { value: '' } });
        await fireEvent.click(screen.getByRole('button', { name: 'Save budget alerts' }));

        // Assert
        await waitFor(() => expect(mutateAsync).toHaveBeenCalledExactlyOnceWith({ budget_alert_thresholds: [] }));
    });

    it('keeps unsaved edits when the organization refreshes', async () => {
        // Arrange
        const { rerender } = render(OrganizationBudgetAlertCard, { organization: organizationWith([50]) });
        const input = screen.getByLabelText<HTMLInputElement>('Threshold percentages');
        await fireEvent.input(input, { target: { value: '90, 10' } });

        // Act
        await rerender({ organization: organizationWith([77]) });

        // Assert
        expect(input.value).toBe('90, 10');
    });

    it('shows changes made elsewhere after a save', async () => {
        // Arrange
        const { rerender } = render(OrganizationBudgetAlertCard, { organization: organizationWith([50]) });
        const input = screen.getByLabelText<HTMLInputElement>('Threshold percentages');
        await fireEvent.input(input, { target: { value: '90, 10' } });
        await fireEvent.click(screen.getByRole('button', { name: 'Save budget alerts' }));

        // Act
        await rerender({ organization: organizationWith([40]) });

        // Assert
        await waitFor(() => expect(input.value).toBe('40'));
    });
});
