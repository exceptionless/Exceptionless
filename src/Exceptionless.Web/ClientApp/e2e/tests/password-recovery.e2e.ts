import { E2E_TEST_PASSWORD, expect, test } from '../fixtures/e2e-test';
import { seedRepresentativeEvent } from '../support/event-data';

const RESET_PASSWORD = `${E2E_TEST_PASSWORD}-reset`;

test.skip(process.env.E2E_ENV === 'production', 'Password recovery requires local Mailpit.');
test.use({ e2eCleanupPassword: RESET_PASSWORD, e2eInjectBrowserToken: false, e2eUseInvitedUser: true });

test('user can reset a forgotten password and log in @signup', async ({ e2eApi, e2eScenario, page }) => {
    // New organizations without events land on client setup; give this one an event so it lands on Stacks.
    await seedRepresentativeEvent(e2eApi, e2eScenario.userToken, e2eScenario);

    await test.step('request a password reset through the UI', async () => {
        await page.goto('/forgot-password');
        await page.getByLabel('Email', { exact: true }).fill(e2eScenario.email);
        await page.getByRole('button', { name: 'Send Reset Email' }).click();

        await expect(page).toHaveURL(/\/login(?:[?#]|$)/);
        await expect(page.getByText('Please check your inbox for the password reset email.')).toBeVisible();
    });

    const resetLink = await test.step('read the reset link from local mail', async () => {
        return await e2eApi.pollForMailLink(e2eScenario.email, 'reset-password');
    });

    await test.step('change the password through the emailed route', async () => {
        await page.goto(resetLink);
        await page.getByLabel('New Password', { exact: true }).fill(RESET_PASSWORD);
        await page.getByLabel('Confirm Password', { exact: true }).fill(RESET_PASSWORD);
        await page.getByRole('button', { name: 'Change Password' }).click();

        await expect(page).toHaveURL(/\/login(?:[?#]|$)/);
        await expect(page.getByText('You have successfully changed your password.')).toBeVisible();
    });

    await test.step('log in with the new password', async () => {
        await page.getByLabel('Email', { exact: true }).fill(e2eScenario.email);
        await page.getByPlaceholder('Enter password').fill(RESET_PASSWORD);
        await page.getByRole('button', { exact: true, name: 'Login' }).click();

        await expect(page.getByRole('heading', { name: 'All' })).toBeVisible({ timeout: 30_000 });
        await expect(page).toHaveURL(/\/stack\/all(?:[?#]|$)/);
    });
});

test('a reset link does not send its token in the Referer header @signup', async ({ e2eApi, page }) => {
    // Arrange
    const unknownToken = 'aB3'.repeat(13) + 'z';
    const cancelRequest = page.waitForRequest('**/api/v2/auth/cancel-reset-password/**');

    // Act
    await page.goto(`/reset-password/${unknownToken}?cancel=true`);
    const referer = await (await cancelRequest).headerValue('referer');

    // Assert
    expect(referer).toBe(`${e2eApi.environment.appUrl}/`);
});
