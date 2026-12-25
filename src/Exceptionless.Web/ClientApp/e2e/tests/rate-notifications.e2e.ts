import { createReferenceId, expect, test } from '../fixtures/e2e-test';

test.skip(process.env.E2E_ENV === 'production', 'Receiving the email requires local Mailpit.');
test.use({ e2eUseGeneratedUser: true, viewport: { height: 844, width: 390 } });

test('user can add a rate notification, receive its email once, and change or remove it on a phone', async ({ e2eApi, e2eScenario, page }) => {
    const { email, projectId, projectName, projectToken, run, userToken } = e2eScenario;
    const dialog = page.getByRole('alertdialog');

    await test.step('add a rule', async () => {
        // Arrange
        await page.goto(await e2eApi.pollForMailLink(email, 'verify-email'));
        await page.getByText(`Verified ${email}.`).waitFor();

        // Act
        await page.goto(`/account/notifications?project=${projectId}`);
        await page.getByRole('button', { name: 'Add Rate Notification' }).click();
        await dialog.getByLabel('Threshold').fill('3');
        await dialog.getByLabel('Within').click();
        await page.getByRole('option', { name: '15 minutes' }).click();
        await dialog.getByRole('button', { name: 'Save' }).click();

        // Assert
        await expect(dialog).toBeHidden();
        await expect(page.getByText('3 errors in 15 minutes')).toBeVisible();
        const hasHorizontalScroll = await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
        expect(hasHorizontalScroll).toBe(false);
    });

    await test.step('receive one email when errors reach the threshold', async () => {
        // Arrange
        const subject = `[${projectName}] 3 errors in 15 minutes`;

        // Act
        for (let index = 1; index <= 4; index++) {
            const referenceId = createReferenceId(run, `-rate-${index}`);
            await e2eApi.submitEvent(projectId, projectToken, {
                '@simple_error': { message: `Rate notification ${run}`, type: 'RateNotificationException' },
                reference_id: referenceId,
                type: 'error'
            });
            await e2eApi.pollForEventByReference(userToken, projectId, referenceId);
        }

        // Assert
        await expect.poll(() => e2eApi.countMail(subject), { timeout: 30_000 }).toBe(1);
        expect(await e2eApi.countMail(`[${projectName}] 4 errors in 15 minutes`)).toBe(0);
    });

    await test.step('changing a switch keeps the rule', async () => {
        // Arrange
        const saved = page.waitForResponse(
            (response) => response.request().method() === 'POST' && response.url().endsWith(`/projects/${projectId}/notifications`)
        );

        // Act
        await page.locator('#report_new_events').click();
        await saved;
        await page.reload();

        // Assert
        await expect(page.locator('#report_new_events')).toBeChecked();
        await expect(page.getByText('3 errors in 15 minutes')).toBeVisible();
    });

    await test.step('edit and remove the rule', async () => {
        // Act
        await page.getByRole('button', { name: 'Edit 3 errors in 15 minutes' }).click();
        await dialog.getByLabel('Count').click();
        await page.getByRole('option', { name: 'All events' }).click();
        await dialog.getByLabel('Wait before the next email').click();
        await page.getByRole('option', { name: '1 day' }).click();
        await dialog.getByRole('button', { name: 'Save' }).click();
        await page.getByText('3 events in 15 minutes').waitFor();
        await page.reload();

        // Assert
        await expect(page.getByText('3 events in 15 minutes')).toBeVisible();
        await expect(page.getByText('Waits 1 day before the next email.')).toBeVisible();

        // Act
        const removed = page.waitForResponse(
            (response) => response.request().method() === 'POST' && response.url().endsWith(`/projects/${projectId}/notifications`)
        );
        await page.getByRole('button', { name: 'Remove 3 events in 15 minutes' }).click();
        await removed;
        await page.reload();

        // Assert
        await expect(page.getByRole('button', { name: 'Add Rate Notification' })).toBeEnabled();
        await expect(page.getByText('3 events in 15 minutes')).toBeHidden();
    });
});
