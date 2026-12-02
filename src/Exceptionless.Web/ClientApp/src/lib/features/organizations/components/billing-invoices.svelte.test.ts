import { fireEvent, render, screen } from '@testing-library/svelte';
import { describe, expect, it, vi } from 'vitest';

import BillingInvoices from './billing-invoices.svelte';

const paidInvoiceId = '671f17bb3d274d1f38a5c201';
const invoices = [
    {
        date: '2026-07-01T14:32:00Z',
        id: paidInvoiceId,
        paid: true,
        status: 'paid',
        total: 199
    },
    {
        date: '2026-06-01T14:29:00Z',
        id: '665dbff6bc16d969f98f44c2',
        paid: false,
        status: 'open',
        total: 199
    }
];

describe('BillingInvoices', () => {
    it('renders invoice amounts and statuses and opens a selected invoice', async () => {
        // Arrange
        const onopeninvoice = vi.fn();

        // Act
        render(BillingInvoices, { invoices, onopeninvoice });

        // Assert
        expect(screen.getByText('Paid')).toBeTruthy();
        expect(screen.getByText('Payment due')).toBeTruthy();

        // Act
        await fireEvent.click(screen.getByText(paidInvoiceId));

        // Assert
        expect(onopeninvoice).toHaveBeenCalledWith(paidInvoiceId);

        // Act
        await fireEvent.click(screen.getAllByRole('button', { name: 'Actions' })[0]!);
        await fireEvent.click(await screen.findByText('View Payment'));

        // Assert
        expect(onopeninvoice).toHaveBeenNthCalledWith(2, paidInvoiceId);
    });

    it('renders the empty state', () => {
        // Arrange
        const props = {};

        // Act
        render(BillingInvoices, props);

        // Assert
        expect(screen.getByText('No invoices were found.')).toBeTruthy();
    });

    it('renders the loading state', () => {
        // Arrange
        const props = { isLoading: true };

        // Act
        render(BillingInvoices, props);

        // Assert
        expect(screen.getByRole('status', { name: 'Loading invoices' })).toBeTruthy();
    });

    it('renders the error state', () => {
        // Arrange
        const props = { hasError: true };

        // Act
        render(BillingInvoices, props);

        // Assert
        expect(screen.getByText('Unable to load invoice data.')).toBeTruthy();
    });
});
