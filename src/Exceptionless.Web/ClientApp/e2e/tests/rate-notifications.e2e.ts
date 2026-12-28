import { expect, test } from '../fixtures/e2e-test';

test.skip(process.env.E2E_ENV === 'production', 'Receiving the email requires local Mailpit.');
test.use({ e2eUseGeneratedUser: true, viewport: { height: 400, width: 390 } });

test('user can add a rate notification on a short phone screen and receive its email', async ({ e2eApi, e2eScenario, page }) => {
    // Arrange
    const { email, projectId, projectName, projectToken, run } = e2eScenario;
    const dialog = page.getByRole('alertdialog');
    await page.goto(await e2eApi.pollForMailLink(email, 'verify-email'));
    await page.getByText(`Verified ${email}.`).waitFor();
    await page.goto(`/account/notifications?project=${projectId}`);

    // Act
    await page.getByRole('button', { name: 'Add Rate Notification' }).click();
    await dialog.getByLabel('Count').click();
    await page.getByRole('option', { name: 'All events' }).click();
    await dialog.getByLabel('Threshold').fill('3');
    await dialog.getByLabel('Within').click();
    await page.getByRole('option', { name: '15 minutes' }).click();
    await dialog.getByLabel('Wait before the next email').click();
    await page.getByRole('option', { name: '1 day' }).click();
    await dialog.getByRole('button', { name: 'Save' }).click();
    await dialog.waitFor({ state: 'hidden' });
    for (let index = 1; index <= 3; index++) {
        await e2eApi.submitEvent(projectId, projectToken, { message: `Rate notification ${run} ${index}`, type: 'log' });
    }

    // Assert
    await expect(page.getByText('3 events in 15 minutes')).toBeVisible();
    await expect(page.getByText('Waits 1 day before the next email.')).toBeVisible();
    const hasHorizontalScroll = await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
    expect(hasHorizontalScroll).toBe(false);
    await expect.poll(() => e2eApi.countMail(`[${projectName}] 3 events in 15 minutes`), { timeout: 30_000 }).toBe(1);
});
