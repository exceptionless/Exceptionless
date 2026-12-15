import { fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const { deleteOrganizationData, postOrganizationData } = vi.hoisted(() => ({
    deleteOrganizationData: vi.fn(async () => true),
    postOrganizationData: vi.fn<(variables: { key: string; organizationId: string; value: string }) => Promise<boolean>>()
}));

vi.mock('$app/paths', () => ({
    resolve: (path: string) => path
}));

vi.mock('$app/navigation', () => ({
    beforeNavigate: vi.fn()
}));

vi.mock('$app/state', () => ({
    page: { params: { organizationId: 'organization-id' } }
}));

vi.mock('$app/env/public', () => ({
    PUBLIC_BASE_URL: 'http://localhost',
    PUBLIC_ENABLE_ACCOUNT_CREATION: 'false',
    PUBLIC_EXCEPTIONLESS_API_KEY: '',
    PUBLIC_EXCEPTIONLESS_SERVER_URL: '',
    PUBLIC_GITHUB_APPID: '',
    PUBLIC_GOOGLE_APPID: '',
    PUBLIC_MICROSOFT_APPID: '',
    PUBLIC_SLACK_APPID: '',
    PUBLIC_STRIPE_PUBLISHABLE_KEY: ''
}));

vi.mock('#features/organizations/api.svelte.ts', () => ({
    deleteOrganizationDataMutation: () => ({ mutateAsync: deleteOrganizationData }),
    getInvoicesQuery: () => ({ data: { data: [] }, error: null, isLoading: false }),
    getOrganizationQuery: () => ({
        get data() {
            return organization;
        },
        error: null,
        isLoading: false,
        isSuccess: true
    }),
    postOrganizationDataMutation: () => ({ mutateAsync: postOrganizationData })
}));

vi.mock('#shared/query-params/index.ts', () => ({
    createQueryParameters: () => ({ changePlan: false })
}));

vi.mock('svelte-sonner', () => ({
    toast: {
        dismiss: vi.fn(),
        error: vi.fn(),
        info: vi.fn(),
        success: vi.fn()
    }
}));

import BillingPage from './+page.svelte';

const organization = $state({ data: {} as Record<string, string>, id: 'organization-id', plan_name: 'Free' });

beforeEach(() => {
    organization.data = {};
    postOrganizationData.mockImplementation(async ({ key, value }) => {
        organization.data[key] = value;
        return true;
    });
});

afterEach(() => {
    vi.clearAllMocks();
});

describe('Billing page', () => {
    it('autosaves billing information after initializing the form', async () => {
        // Arrange
        render(BillingPage);

        // Act
        await fireEvent.input(screen.getByLabelText('Billing name'), { target: { value: 'Acme, Inc.' } });

        // Assert
        await waitFor(
            () => {
                expect(postOrganizationData).toHaveBeenCalledWith({
                    key: 'billing_name',
                    organizationId: 'organization-id',
                    value: 'Acme, Inc.'
                });
            },
            { timeout: 2000 }
        );
        expect(deleteOrganizationData).not.toHaveBeenCalled();
    });

    it('keeps local edits and adopts refreshed clean fields after an earlier save', async () => {
        // Arrange
        render(BillingPage);
        const name = screen.getByLabelText<HTMLInputElement>('Billing name');
        const address = screen.getByLabelText<HTMLTextAreaElement>('Billing address');
        const form = name.closest('form')!;

        // Act
        await fireEvent.input(name, { target: { value: 'First save' } });
        await fireEvent.submit(form);

        // Assert
        await waitFor(() => expect(organization.data.billing_name).toBe('First save'));

        // Act
        await fireEvent.input(address, { target: { value: 'Local address' } });

        // Act
        organization.data = { billing_address: 'Remote address', billing_name: 'Remote name' };

        // Assert
        await waitFor(() => expect(name.value).toBe('Remote name'));
        expect(address.value).toBe('Local address');

        // Act
        await fireEvent.submit(form);

        // Assert
        await waitFor(() => expect(organization.data.billing_address).toBe('Local address'));
        expect(organization.data.billing_name).toBe('Remote name');
        expect(postOrganizationData).toHaveBeenCalledTimes(2);
    });

    it.each(['Latest name', 'Original name'])('saves %s entered while a previous submission is pending', async (nextName) => {
        // Arrange
        organization.data = { billing_name: 'Original name' };
        const firstWrite = Promise.withResolvers<void>();
        postOrganizationData.mockImplementationOnce(async ({ key, value }) => {
            await firstWrite.promise;
            organization.data[key] = value;
            return true;
        });
        render(BillingPage);
        const name = screen.getByLabelText('Billing name');
        const form = name.closest('form')!;

        // Act
        await fireEvent.input(name, { target: { value: 'First name' } });
        await fireEvent.submit(form);

        // Assert
        await waitFor(() => expect(postOrganizationData).toHaveBeenCalledTimes(1));

        // Act
        await fireEvent.input(name, { target: { value: nextName } });
        await fireEvent.submit(form);

        // Assert
        expect(postOrganizationData).toHaveBeenCalledTimes(1);

        // Act
        firstWrite.resolve();

        // Assert
        await waitFor(() => expect(postOrganizationData).toHaveBeenCalledTimes(2));
        expect(organization.data.billing_name).toBe(nextName);
        expect((name as HTMLInputElement).value).toBe(nextName);
        expect(postOrganizationData).toHaveBeenLastCalledWith({ key: 'billing_name', organizationId: 'organization-id', value: nextName });
    });

    it('retains input after a failed save and lets the next edit retry', async () => {
        // Arrange
        postOrganizationData.mockRejectedValueOnce(new Error('Save failed'));
        render(BillingPage);
        const name = screen.getByLabelText('Billing name');
        const form = name.closest('form')!;

        // Act
        await fireEvent.input(name, { target: { value: 'Unsaved name' } });
        await fireEvent.submit(form);

        // Assert
        await waitFor(() => expect(screen.getByText(/Error saving billing information/)).toBeTruthy());
        expect((name as HTMLInputElement).value).toBe('Unsaved name');
        expect(organization.data.billing_name).toBeUndefined();

        // Act
        await fireEvent.input(name, { target: { value: 'Retried name' } });
        await fireEvent.submit(form);

        // Assert
        await waitFor(() => expect(organization.data.billing_name).toBe('Retried name'));
        await waitFor(() => expect(screen.queryByText(/Error saving billing information/)).toBeNull());
    });
});
