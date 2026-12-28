import type { Page } from '@playwright/test';

import { expect, test } from '../fixtures/e2e-test';

test('billing shows older invoices on the next page', async ({ e2eScenario, page }) => {
    // Arrange
    await mockInvoicePages(page, e2eScenario.organizationId);
    await page.goto(`/organization/${e2eScenario.organizationId}/billing`);

    // Act
    await page.getByRole('button', { name: 'Go to next page' }).click();

    // Assert
    await expect(page.getByRole('cell', { name: /^invoice-/ })).toHaveText(['invoice-2']);
    await expect(page.getByRole('button', { name: 'Go to next page' })).toBeEnabled();
});

test('billing returns to newer invoices from the last page', async ({ e2eScenario, page }) => {
    // Arrange
    await mockInvoicePages(page, e2eScenario.organizationId);
    await page.goto(`/organization/${e2eScenario.organizationId}/billing?after=invoice-2&page=3`);

    // Act
    await page.getByRole('button', { name: 'Go to previous page' }).click();

    // Assert
    await expect(page.getByRole('cell', { name: /^invoice-/ })).toHaveText(['invoice-2']);
    await expect(page.getByRole('button', { name: 'Go to next page' })).toBeEnabled();
});

/** Serves three pages of one invoice each, linked like the API links them. */
async function mockInvoicePages(page: Page, organizationId: string) {
    const invoiceIds = ['invoice-1', 'invoice-2', 'invoice-3'];
    await page.route(`**/api/v2/organizations/${organizationId}/invoices*`, async (route) => {
        const url = new URL(route.request().url());
        const after = url.searchParams.get('after');
        const before = url.searchParams.get('before');
        const index = before ? invoiceIds.indexOf(before) - 1 : after ? invoiceIds.indexOf(after) + 1 : 0;
        const id = invoiceIds[index]!;
        const links = [
            index > 0 ? `<${url.origin}${url.pathname}?before=${id}>; rel="previous"` : undefined,
            index < invoiceIds.length - 1 ? `<${url.origin}${url.pathname}?after=${id}>; rel="next"` : undefined
        ].filter((link) => link !== undefined);
        await route.fulfill({ headers: { Link: links.join(', ') }, json: [{ date: '2026-01-30T00:00:00Z', id, paid: true, status: 'paid', total: 15 }] });
    });
}
