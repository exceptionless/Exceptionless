import { expect, test } from '../fixtures/e2e-test';
import { seedRepresentativeEvent } from '../support/event-data';

test.use({ e2eUseGeneratedUser: true });

test('operator can manage project API keys and follow first-event redirect', async ({ e2eApi, e2eScenario, page }) => {
    await test.step('open API Keys and create another client key', async () => {
        await page.goto(`/project/${e2eScenario.projectId}/api-keys`);

        await expect(page.getByRole('heading', { name: `${e2eScenario.projectName} Settings` })).toBeVisible();
        await expect(page.getByRole('cell', { name: e2eScenario.projectToken })).toBeVisible();
        await page.getByRole('button', { name: 'Add token' }).click();
        await page.getByRole('menuitem', { name: /Client API key/ }).click();
        await expect(page.getByText('Client API key added successfully')).toBeVisible();
        await expect(page.getByRole('row')).toHaveCount(3);
    });

    await test.step('open client setup from API Keys', async () => {
        await page.locator(`a[href="/project/${e2eScenario.projectId}/configure"]`).filter({ hasText: 'Client setup' }).last().click();

        await expect(page).toHaveURL(new RegExp(`/project/${e2eScenario.projectId}/configure(?:[?#]|$)`));
        await expect(page.getByRole('heading', { name: `Send events to ${e2eScenario.projectName}` })).toBeVisible();
    });

    await test.step('celebrate the first event and open project Events', async () => {
        await page.goto(`/project/${e2eScenario.projectId}/configure?redirect=true&type=bash`);
        await expect(page.getByText('Listening for your first event')).toBeVisible();
        await expect(page.getByText(e2eScenario.projectToken, { exact: false }).first()).toBeVisible();

        await seedRepresentativeEvent(e2eApi, e2eScenario.userToken, {
            message: e2eScenario.message,
            projectId: e2eScenario.projectId,
            projectToken: e2eScenario.projectToken,
            referenceId: e2eScenario.referenceId
        });

        // The first event no longer races into an empty list; the user chooses where to go.
        const celebration = page.getByRole('dialog', { name: 'You caught your first event!' });
        await expect(celebration).toBeVisible({ timeout: 30_000 });
        await expect(celebration.getByText(e2eScenario.message)).toBeVisible({ timeout: 30_000 });
        await expect(page).toHaveURL(new RegExp(`/project/${e2eScenario.projectId}/configure`));
        await celebration.getByRole('button', { name: 'See all events' }).click();
        await expect(page).toHaveURL(new RegExp(`/event[?].*project=${e2eScenario.projectId}`), { timeout: 30_000 });
    });
});
