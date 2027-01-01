import { cleanup, render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({ stripeKey: 'pk_test' as string | undefined }));

const organization = { id: 'organization-id', name: 'Acme', plan_id: 'EX_SMALL', plan_name: 'Small' };
const invoice = { date: '2026-01-01T00:00:00Z', id: 'invoice-id', status: 'paid', total: 15 };
const loadedOrganization = { data: organization, isLoading: false, isLoadingError: false };
const loadedInvoices = { data: { data: [invoice], meta: {} }, error: null, isLoading: false };
const queryParams = $state({ after: null, before: null, changePlan: false, page: null });
let organizationQuery: object = loadedOrganization;
let invoicesQuery: object = loadedInvoices;

vi.mock('$app/env/public', async () => {
    const { variables } = await import('../../../../../env');
    return {
        ...Object.fromEntries(Object.keys(variables).map((name) => [name, undefined])),
        get PUBLIC_STRIPE_PUBLISHABLE_KEY() {
            return mocks.stripeKey;
        }
    };
});
vi.mock('$app/paths', () => ({ resolve: (path: string, { id }: { id: string }) => path.replace('/(app)', '').replace('[id]', id) }));
vi.mock('$app/state', () => ({ page: { params: { organizationId: 'organization-id' } } }));
vi.mock('#shared/query-params/index.ts', () => ({ createQueryParameters: () => queryParams }));
vi.mock('#features/assistant/api.svelte.ts', () => ({ getAssistantAccessQuery: () => ({}) }));
vi.mock('#features/organizations/api.svelte.ts', () => ({
    changePlanMutation: () => ({ mutateAsync: vi.fn() }),
    getInvoicesQuery: () => invoicesQuery,
    getOrganizationQuery: () => organizationQuery,
    getPlansQuery: () => ({ data: [], error: null, isLoading: false })
}));
vi.mock('#features/users/api.svelte.ts', () => ({ getMeQuery: () => ({}), getOrganizationUsersQuery: () => ({}) }));

import BillingPage from './+page.svelte';

describe('Billing page', () => {
    beforeEach(() => {
        mocks.stripeKey = 'pk_test';
        queryParams.changePlan = false;
        organizationQuery = loadedOrganization;
        invoicesQuery = loadedInvoices;
    });

    afterEach(() => {
        cleanup();
        vi.restoreAllMocks();
    });

    it.each(['Small', 'Change your plan or billing information.'])('opens the plan dialog from "%s" and keeps it in the URL', async (name) => {
        // Arrange
        render(BillingPage);

        // Act
        await userEvent.click(screen.getByText(name));

        // Assert
        expect(await screen.findByRole('dialog')).toBeTruthy();
        expect(queryParams.changePlan).toBe(true);
    });

    it('opens the plan dialog from a link and removes it from the URL when it closes', async () => {
        // Arrange
        queryParams.changePlan = true;
        render(BillingPage);
        await screen.findByRole('dialog');

        // Act
        await userEvent.keyboard('{Escape}');

        // Assert
        await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
        expect(queryParams.changePlan).toBe(false);
    });

    it('opens the plan dialog again after it was closed', async () => {
        // Arrange
        queryParams.changePlan = true;
        render(BillingPage);
        await screen.findByRole('dialog');
        await userEvent.keyboard('{Escape}');
        await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());

        // Act
        await userEvent.click(screen.getByText('Small'));

        // Assert
        expect(await screen.findByRole('dialog')).toBeTruthy();
    });

    it('shows the plan without a way to change it when Stripe is not configured', () => {
        // Arrange
        mocks.stripeKey = undefined;

        // Act
        render(BillingPage);

        // Assert
        expect(screen.getByText('Small').parentElement?.textContent).toMatch(/You are currently on the\s+Small plan/);
        expect(screen.queryByText('Change your plan or billing information.')).toBeNull();
    });

    it('opens the payment of the clicked invoice in a new tab', async () => {
        // Arrange
        const open = vi.spyOn(window, 'open').mockReturnValue(null);
        render(BillingPage);

        // Act
        await userEvent.click(screen.getByText('invoice-id'));

        // Assert
        expect(open).toHaveBeenCalledExactlyOnceWith('/payment/invoice-id', '_blank');
    });

    it('keeps the plan visible when the invoices cannot be loaded', () => {
        // Arrange
        invoicesQuery = { error: new Error('Unavailable'), isLoading: false };

        // Act
        render(BillingPage);

        // Assert
        expect(screen.getByText('Unable to load invoice data.')).toBeTruthy();
        expect(screen.getByText('Small')).toBeTruthy();
        expect(screen.queryByRole('table')).toBeNull();
    });

    it.each([
        { message: null, name: 'loading', query: { isLoading: true, isLoadingError: false } },
        { message: 'Unable to load organization data.', name: 'failing to load', query: { isLoading: false, isLoadingError: true } }
    ])('hides the plan and invoices while the organization is $name', ({ message, query }) => {
        // Arrange
        organizationQuery = query;

        // Act
        render(BillingPage);

        // Assert
        expect(screen.queryByText('Unable to load organization data.')?.textContent?.trim() ?? null).toBe(message);
        expect(screen.queryByText(/You are currently on the/)).toBeNull();
        expect(screen.queryByRole('table')).toBeNull();
    });
});
