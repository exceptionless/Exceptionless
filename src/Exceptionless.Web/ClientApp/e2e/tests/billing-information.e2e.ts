import { expect, test } from '../fixtures/e2e-test';

test('billing information is saved and a cleared field is removed', async ({ e2eScenario, page, request }) => {
    // Arrange
    const organizationPath = `/api/v2/organizations/${e2eScenario.organizationId}`;
    const headers = { Authorization: `Bearer ${e2eScenario.userToken}` };
    await request.post(`${organizationPath}/data/billing_vat_number`, { data: { value: '12/345/67890' }, failOnStatusCode: true, headers });
    await page.goto(`/organization/${e2eScenario.organizationId}/billing`);

    // Act
    await page.getByRole('textbox', { exact: true, name: 'Billing name' }).fill('Acme GmbH');
    await page.getByRole('textbox', { exact: true, name: 'Billing address' }).fill('1 Main Street\n10115 Berlin');
    await page.getByRole('textbox', { exact: true, name: 'VAT ID' }).fill('DE123456789');
    await page.getByRole('textbox', { exact: true, name: 'VAT number' }).clear();
    await page.getByRole('button', { name: 'Save billing information' }).click();

    // Assert
    await expect(page.getByText('Billing information saved.')).toBeVisible();
    const response = await request.get(organizationPath, { failOnStatusCode: true, headers });
    const { data } = await response.json();
    expect(data).toMatchObject({ billing_address: '1 Main Street\n10115 Berlin', billing_name: 'Acme GmbH', billing_vat_id: 'DE123456789' });
    expect(data).not.toHaveProperty('billing_vat_number');
});
