import { expect, test } from '../fixtures/e2e-test';

test('billing information survives a failed save, persists across reloads, and can be cleared', async ({ e2eScenario, page, request }) => {
    const organizationPath = `/api/v2/organizations/${e2eScenario.organizationId}`;
    const name = page.getByRole('textbox', { exact: true, name: 'Billing name' });
    const address = page.getByRole('textbox', { exact: true, name: 'Billing address' });
    const vatId = page.getByRole('textbox', { exact: true, name: 'VAT ID' });
    const vatNumber = page.getByRole('textbox', { exact: true, name: 'VAT number' });
    const save = page.getByRole('button', { name: 'Save billing information' });
    const saved = page.getByText('Billing information saved.');

    await test.step('keep the input when saving fails', async () => {
        // Arrange
        await page.goto(`/organization/${e2eScenario.organizationId}/billing`);
        await name.fill('Acme GmbH');
        await address.fill('1 Main Street\n10115 Berlin');
        await vatId.fill('DE123456789');
        await vatNumber.fill('12/345/67890');
        await page.route(`**${organizationPath}/data/**`, (route) =>
            route.fulfill({ contentType: 'application/problem+json', json: { status: 500, title: 'Billing save failed' }, status: 500 })
        );

        // Act
        await save.click();

        // Assert
        await expect(page.getByText('Billing save failed')).toBeVisible();
        await expect(name).toHaveValue('Acme GmbH');
        await expect(address).toHaveValue('1 Main Street\n10115 Berlin');
    });

    await test.step('save every field and restore it after a reload', async () => {
        // Arrange
        await page.unroute(`**${organizationPath}/data/**`);

        // Act
        await save.click();

        // Assert
        await expect(saved).toBeVisible();

        // Act
        await page.reload();

        // Assert
        await expect(name).toHaveValue('Acme GmbH');
        await expect(address).toHaveValue('1 Main Street\n10115 Berlin');
        await expect(vatId).toHaveValue('DE123456789');
        await expect(vatNumber).toHaveValue('12/345/67890');
    });

    await test.step('clear one field without changing the others', async () => {
        // Act
        await vatNumber.fill('');
        await save.click();

        // Assert
        await expect(saved).toBeVisible();
        const response = await request.get(organizationPath, { headers: { Authorization: `Bearer ${e2eScenario.userToken}` } });
        expect(response.ok()).toBe(true);
        const { data } = await response.json();
        expect(data).toMatchObject({ billing_address: '1 Main Street\n10115 Berlin', billing_name: 'Acme GmbH', billing_vat_id: 'DE123456789' });
        expect(data).not.toHaveProperty('billing_vat_number');
    });
});
