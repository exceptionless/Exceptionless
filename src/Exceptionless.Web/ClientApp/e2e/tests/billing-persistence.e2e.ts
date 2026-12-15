import { expect, test } from '../fixtures/e2e-test';

const testWithGeneratedUser = test.extend({ e2eUseGeneratedUser: true });

testWithGeneratedUser('billing information persists across reloads and clearing removes its stored key', async ({ e2eScenario, page, request }) => {
    // Arrange
    const headers = { Authorization: `Bearer ${e2eScenario.userToken}` };
    const organizationUrl = `/api/v2/organizations/${e2eScenario.organizationId}`;
    const values = {
        billing_address: '123 Example Street',
        billing_name: 'Billing persistence test',
        billing_vat_id: 'VAT-ID-123',
        billing_vat_number: 'VAT-456'
    };
    const readData = async () => {
        const response = await request.get(organizationUrl, { headers });
        expect(response.ok()).toBe(true);
        return (await response.json()).data as Record<string, unknown>;
    };

    // Act
    await page.goto(`/organization/${e2eScenario.organizationId}/billing`);
    await page.getByRole('textbox', { exact: true, name: 'Billing name' }).fill(values.billing_name);
    await page.getByRole('textbox', { exact: true, name: 'Billing address' }).fill(values.billing_address);
    await page.getByRole('textbox', { exact: true, name: 'VAT ID' }).fill(values.billing_vat_id);
    await page.getByRole('textbox', { exact: true, name: 'VAT number' }).fill(values.billing_vat_number);
    await page.getByRole('textbox', { exact: true, name: 'VAT number' }).blur();

    // Assert
    await expect.poll(readData).toMatchObject(values);

    // Act
    await page.reload();

    // Assert
    await expect(page.getByRole('textbox', { exact: true, name: 'Billing name' })).toHaveValue(values.billing_name);
    await expect(page.getByRole('textbox', { exact: true, name: 'Billing address' })).toHaveValue(values.billing_address);
    await expect(page.getByRole('textbox', { exact: true, name: 'VAT ID' })).toHaveValue(values.billing_vat_id);
    await expect(page.getByRole('textbox', { exact: true, name: 'VAT number' })).toHaveValue(values.billing_vat_number);

    // Act
    await page.getByRole('textbox', { exact: true, name: 'VAT number' }).fill('');
    await page.getByRole('textbox', { exact: true, name: 'VAT number' }).blur();

    // Assert
    await expect.poll(readData).not.toHaveProperty('billing_vat_number');
    await expect
        .poll(readData)
        .toMatchObject({ billing_address: values.billing_address, billing_name: values.billing_name, billing_vat_id: values.billing_vat_id });

    // Act
    await page.reload();

    // Assert
    await expect(page.getByRole('textbox', { exact: true, name: 'VAT number' })).toHaveValue('');
});

test('a refreshed billing address survives the next edit in an already edited tab', async ({ browser, e2eScenario, page, request }) => {
    // Arrange
    const billingPath = `/organization/${e2eScenario.organizationId}/billing`;
    await page.goto(billingPath);
    const name = page.getByRole('textbox', { exact: true, name: 'Billing name' });
    const address = page.getByRole('textbox', { exact: true, name: 'Billing address' });
    const otherContext = await browser.newContext({
        baseURL: new URL(page.url()).origin,
        ignoreHTTPSErrors: true,
        storageState: await page.context().storageState()
    });

    try {
        const otherPage = await otherContext.newPage();
        await otherPage.goto(billingPath);
        const otherName = otherPage.getByRole('textbox', { exact: true, name: 'Billing name' });
        const otherAddress = otherPage.getByRole('textbox', { exact: true, name: 'Billing address' });

        // Act
        await name.fill('Original name');

        // Assert
        await expect(otherName).toHaveValue('Original name');

        // Act
        await otherAddress.fill('Address from another tab');

        // Assert
        await expect(address).toHaveValue('Address from another tab');

        // Act
        await name.fill('Updated name');

        // Assert
        await expect(otherName).toHaveValue('Updated name');
        const response = await request.get(`/api/v2/organizations/${e2eScenario.organizationId}`, {
            headers: { Authorization: `Bearer ${e2eScenario.userToken}` }
        });
        expect(response.ok()).toBe(true);
        expect((await response.json()).data).toMatchObject({ billing_address: 'Address from another tab', billing_name: 'Updated name' });
    } finally {
        await otherContext.close();
    }
});
