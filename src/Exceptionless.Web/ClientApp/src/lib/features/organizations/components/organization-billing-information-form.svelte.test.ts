import type { BeforeNavigate } from '$app/navigation';

import { fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { ViewOrganization } from '#features/organizations/models.ts';

const state = vi.hoisted(() => ({
    beforeNavigate: undefined as ((navigation: BeforeNavigate) => void) | undefined,
    save: vi.fn(),
    success: vi.fn()
}));
vi.mock('$app/navigation', () => ({
    beforeNavigate: (callback: (navigation: BeforeNavigate) => void) => (state.beforeNavigate = callback)
}));
vi.mock('svelte-sonner', () => ({ toast: { success: state.success } }));
vi.mock('#features/organizations/api.svelte.ts', () => ({
    updateOrganizationData: () => ({ isPending: false, mutateAsync: state.save })
}));

import OrganizationBillingInformationForm from './organization-billing-information-form.svelte';

function getField(name: string) {
    return screen.getByRole('textbox', { name });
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

    it('saves only the edited fields and treats them as saved', async () => {
        // Arrange
        render(OrganizationBillingInformationForm, { organization: getOrganization({ Billing_Name: 'Acme', billing_vat_id: 'DE123' }) });
        expect(getSaveButton()).toBeDisabled();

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

        // Act
        await fireEvent.click(getSaveButton());

        // Assert
        expect(await screen.findByText('Unable to save billing information. Please try again.')).toBeVisible();
        expect(getField('Billing name')).toHaveValue('Acme');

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
        await rerender({ organization: getOrganization({ billing_address: 'Berlin', billing_name: 'Acme' }) });

        // Assert
        expect(getField('Billing name')).toHaveValue('Acme GmbH');

        // Act
        await fireEvent.click(getSaveButton());

        // Assert
        await waitFor(() => expect(state.save).toHaveBeenCalledExactlyOnceWith({ billing_name: 'Acme GmbH' }));
        await waitFor(() => expect(getField('Billing address')).toHaveValue('Berlin'));
    });

    it('does not send a field whose edit was undone', async () => {
        // Arrange
        const { rerender } = render(OrganizationBillingInformationForm, { organization: getOrganization({ billing_name: 'Acme' }) });
        await fireEvent.input(getField('Billing address'), { target: { value: 'Berlin' } });
        await fireEvent.input(getField('Billing name'), { target: { value: 'x'.repeat(201) } });
        await fireEvent.click(getSaveButton());
        expect(await screen.findByText('Billing name must be 200 characters or fewer.')).toBeVisible();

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

    it('rejects a value that is too long without saving it', async () => {
        // Arrange
        render(OrganizationBillingInformationForm, { organization: getOrganization() });
        await fireEvent.input(getField('VAT ID'), { target: { value: 'x'.repeat(51) } });

        // Act
        await fireEvent.click(getSaveButton());

        // Assert
        expect(await screen.findByText('VAT ID must be 50 characters or fewer.')).toBeVisible();
        expect(state.save).not.toHaveBeenCalled();
    });

    it('asks before leaving with unsaved edits', async () => {
        // Arrange
        const confirm = vi.spyOn(window, 'confirm').mockReturnValue(false);
        const cancel = vi.fn();
        const navigation = { cancel, shallow: false, willUnload: false } as unknown as BeforeNavigate;
        render(OrganizationBillingInformationForm, { organization: getOrganization() });

        // Act
        state.beforeNavigate?.(navigation);

        // Assert
        expect(confirm).not.toHaveBeenCalled();
        expect(cancel).not.toHaveBeenCalled();

        // Act
        await fireEvent.input(getField('Billing name'), { target: { value: 'Acme' } });
        state.beforeNavigate?.(navigation);

        // Assert
        expect(confirm).toHaveBeenCalledOnce();
        expect(cancel).toHaveBeenCalledOnce();
    });
});
