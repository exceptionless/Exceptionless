import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { toast } from 'svelte-sonner';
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
        vi.clearAllMocks();
        mutateAsync.mockReset();
        mutateAsync.mockImplementation(async (changes) => ({ ...changes, id: 'organization-id' }));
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

    it.each([
        { current: [], entered: '50, 80', name: 'turning alerts on' },
        { current: [50], entered: '', name: 'turning alerts off' }
    ])('keeps the edits and reports an error when an older API ignores $name', async ({ current, entered }) => {
        // Arrange
        mutateAsync.mockResolvedValue({ id: 'organization-id' });
        render(OrganizationBudgetAlertCard, { organization: organizationWith(current) });
        const input = screen.getByLabelText<HTMLInputElement>('Threshold percentages');
        await fireEvent.input(input, { target: { value: entered } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Save budget alerts' }));

        // Assert
        expect(await screen.findByText(/did not save these thresholds/)).toBeTruthy();
        expect(input.value).toBe(entered);
        expect(toast.success).not.toHaveBeenCalled();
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
