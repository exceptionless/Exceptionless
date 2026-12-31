import { fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { ViewOrganization } from '#features/organizations/models.ts';

const state = vi.hoisted(() => ({
    save: vi.fn(),
    success: vi.fn()
}));
vi.mock('svelte-sonner', () => ({ toast: { success: state.success } }));
vi.mock('#features/organizations/api.svelte.ts', () => ({
    updateOrganizationData: () => ({ isPending: false, mutateAsync: state.save })
}));

import OrganizationBillingInformationForm from './organization-billing-information-form.svelte';

function getField<T extends HTMLElement>(name: string) {
    return screen.getByRole<T>('textbox', { name });
}

function getOrganization(data?: Record<string, string>) {
    return { data, id: '537650f3b77efe23a47914f3' } as unknown as ViewOrganization;
}

function getSaveButton() {
    return screen.getByRole('button', { name: 'Save billing information' });
}

describe('OrganizationBillingInformationForm', () => {
    beforeEach(() => {
        state.save.mockReset().mockResolvedValue(undefined);
        state.success.mockClear();
    });

    it('saves only the edited fields', async () => {
        // Arrange
        render(OrganizationBillingInformationForm, { organization: getOrganization({ Billing_Name: 'Acme', billing_vat_id: 'DE123' }) });

        // Act
        await fireEvent.input(getField('Billing address'), { target: { value: ' 1 Main St\nDallas ' } });
        await fireEvent.input(getField('VAT ID'), { target: { value: '' } });
        await fireEvent.click(getSaveButton());

        // Assert
        await waitFor(() => expect(state.success).toHaveBeenCalledOnce());
        expect(state.save).toHaveBeenCalledExactlyOnceWith({ billing_address: '1 Main St\nDallas', billing_vat_id: '' });
        expect(getField('Billing name')).toHaveValue('Acme');
        expect(getField('Billing address')).toHaveValue('1 Main St\nDallas');
        await waitFor(() => expect(getSaveButton()).toBeDisabled());
    });

    it('sends a value that is changed back after a save', async () => {
        // Arrange
        render(OrganizationBillingInformationForm, { organization: getOrganization({ billing_vat_id: 'DE123' }) });
        await fireEvent.input(getField('VAT ID'), { target: { value: '' } });
        await fireEvent.click(getSaveButton());
        await vi.waitUntil(() => state.success.mock.calls.length === 1);

        // Act
        await fireEvent.input(getField('VAT ID'), { target: { value: 'DE123' } });
        await fireEvent.click(getSaveButton());

        // Assert
        await waitFor(() => expect(state.save).toHaveBeenLastCalledWith({ billing_vat_id: 'DE123' }));
    });

    it('keeps the input after a failed save so it can be saved again', async () => {
        // Arrange
        state.save.mockRejectedValueOnce(new TypeError());
        render(OrganizationBillingInformationForm, { organization: getOrganization() });
        await fireEvent.input(getField('Billing name'), { target: { value: 'Acme' } });
        await fireEvent.click(getSaveButton());
        await screen.findByText('Unable to save billing information. Please try again.');

        // Act
        await fireEvent.click(getSaveButton());

        // Assert
        await waitFor(() => expect(state.success).toHaveBeenCalledOnce());
        expect(state.save).toHaveBeenLastCalledWith({ billing_name: 'Acme' });
    });

    it('does not lose an edit or overwrite another change when the organization refreshes', async () => {
        // Arrange
        const { rerender } = render(OrganizationBillingInformationForm, { organization: getOrganization({ billing_name: 'Acme' }) });
        await fireEvent.input(getField('Billing name'), { target: { value: 'Acme GmbH' } });

        // Act
        await rerender({ organization: getOrganization({ billing_name: 'Acme', billing_vat_id: 'DE123' }) });
        const shownVatId = getField<HTMLInputElement>('VAT ID').value;
        await fireEvent.input(getField('VAT ID'), { target: { value: `${shownVatId}x` } });
        await fireEvent.input(getField('VAT ID'), { target: { value: shownVatId } });
        await fireEvent.click(getSaveButton());

        // Assert
        await waitFor(() => expect(state.save).toHaveBeenCalledExactlyOnceWith({ billing_name: 'Acme GmbH' }));
        expect(shownVatId).toBe('DE123');
    });

    it('saves an edit when another stored value is over the limit', async () => {
        // Arrange
        render(OrganizationBillingInformationForm, { organization: getOrganization({ billing_name: 'x'.repeat(201) }) });
        await fireEvent.input(getField('VAT ID'), { target: { value: 'DE123' } });

        // Act
        await fireEvent.click(getSaveButton());

        // Assert
        await waitFor(() => expect(state.save).toHaveBeenCalledExactlyOnceWith({ billing_vat_id: 'DE123' }));
    });

    it('does not send a field whose edit was undone', async () => {
        // Arrange
        const { rerender } = render(OrganizationBillingInformationForm, { organization: getOrganization({ billing_name: 'Acme' }) });
        await fireEvent.input(getField('Billing address'), { target: { value: 'Berlin' } });
        await fireEvent.input(getField('Billing name'), { target: { value: 'x'.repeat(201) } });
        await fireEvent.click(getSaveButton());
        await screen.findByText('Billing name must be 200 characters or fewer.');

        // Act
        await fireEvent.input(getField('Billing name'), { target: { value: 'Acme' } });
        await rerender({ organization: getOrganization({ billing_name: 'Acme GmbH' }) });
        await fireEvent.click(getSaveButton());

        // Assert
        await waitFor(() => expect(state.save).toHaveBeenCalledExactlyOnceWith({ billing_address: 'Berlin' }));
        await waitFor(() => expect(getField('Billing name')).toHaveValue('Acme GmbH'));
    });

    it('shows a refreshed value after a field was visited without editing it', async () => {
        // Arrange
        const { rerender } = render(OrganizationBillingInformationForm, { organization: getOrganization({ billing_name: 'Acme' }) });
        await fireEvent.focus(getField('Billing name'));
        await fireEvent.blur(getField('Billing name'));

        // Act
        await rerender({ organization: getOrganization({ billing_name: 'Acme GmbH' }) });

        // Assert
        await waitFor(() => expect(getField('Billing name')).toHaveValue('Acme GmbH'));
    });
});
