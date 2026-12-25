import { expect, test } from '../fixtures/e2e-test';

test('billing pages to the oldest invoice and back', async ({ e2eScenario, page }) => {
    // Arrange
    const pageSize = 12;
    const invoices = Array.from({ length: 30 }, (_, index) => ({
        date: new Date(Date.UTC(2026, 0, 30 - index)).toISOString(),
        id: `invoice-${String(index + 1).padStart(2, '0')}`,
        paid: true,
        status: 'paid',
        total: 15
    }));
    await page.route(`**/api/v2/organizations/${e2eScenario.organizationId}/invoices*`, async (route) => {
        const url = new URL(route.request().url());
        const after = url.searchParams.get('after');
        const before = url.searchParams.get('before');
        const end = before ? invoices.findIndex((invoice) => invoice.id === before) : undefined;
        const start = before ? Math.max(0, end! - pageSize) : after ? invoices.findIndex((invoice) => invoice.id === after) + 1 : 0;
        const pageInvoices = invoices.slice(start, end ?? start + pageSize);
        const links = [
            start > 0 ? `<${url.origin}${url.pathname}?before=${pageInvoices[0]!.id}>; rel="previous"` : undefined,
            start + pageInvoices.length < invoices.length ? `<${url.origin}${url.pathname}?after=${pageInvoices.at(-1)!.id}>; rel="next"` : undefined
        ].filter((link) => link !== undefined);
        await route.fulfill({ headers: links.length > 0 ? { Link: links.join(', ') } : {}, json: pageInvoices });
    });
    const invoiceIds = page.getByRole('cell', { name: /^invoice-\d+$/ });
    const newer = page.getByRole('button', { name: 'Newer invoices' });
    const older = page.getByRole('button', { name: 'Older invoices' });
    const expectInvoices = (first: number, last: number) => expect(invoiceIds).toHaveText(invoices.slice(first - 1, last).map((invoice) => invoice.id));

    // Act
    await page.goto(`/organization/${e2eScenario.organizationId}/billing`);

    // Assert
    await expectInvoices(1, 12);
    await expect(newer).toBeDisabled();

    // Act
    await older.click();

    // Assert
    await expectInvoices(13, 24);
    await expect(newer).toBeEnabled();

    // Act
    await page.goBack();

    // Assert
    await expectInvoices(1, 12);

    // Act
    await older.click();

    // Assert
    await expectInvoices(13, 24);

    // Act
    await older.click();

    // Assert
    await expectInvoices(25, 30);
    await expect(older).toBeDisabled();

    // Act
    await newer.click();

    // Assert
    await expectInvoices(13, 24);
    await expect(newer).toBeEnabled();
    await expect(older).toBeEnabled();
});
