import type { Page } from '@playwright/test';

import { expect, test } from '../fixtures/e2e-test';
import { trackPendingApiRequests } from '../support/api-request-monitor';
import { ExceptionlessE2EJourney } from '../support/exceptionless-journey';
import { getVisibleText } from '../support/page-helpers';

test('filter chips keep the order the user arranges until it is saved with the view', async ({ e2eApi, e2eScenario, page }) => {
    // Arrange
    const pendingApiRequests = trackPendingApiRequests(page);
    const journey = ExceptionlessE2EJourney.fromScenario(page, e2eApi, e2eScenario);
    const viewName = `E2E Chip Order ${journey.run.slice(-36)}`;
    await journey.submitRepresentativeEvent();
    await pendingApiRequests.waitForPendingRequests();
    await page.goto(`/event?reference=${encodeURIComponent(journey.referenceId)}&time=90d`);
    await expect(getVisibleText(page, journey.message)).toBeVisible({ timeout: 30_000 });
    await saveViewAs(page, viewName);

    await test.step('moving a chip marks the view as changed', async () => {
        // Arrange
        await expect.poll(() => getChipTitles(page)).toEqual(['Date', 'Reference']);
        await page
            .getByRole('button', { name: /^Reference/ })
            .filter({ visible: true })
            .first()
            .click();

        // Act
        await page.getByRole('button', { name: 'Move filter left' }).click();
        await page.keyboard.press('Escape');

        // Assert
        await expect.poll(() => getChipTitles(page)).toEqual(['Reference', 'Date']);
        await expect(page.getByLabel('Unsaved view changes')).toBeVisible();
    });

    await test.step('the order survives URL changes within the view', async () => {
        // Arrange
        await page.getByRole('button', { name: /^Date/ }).filter({ visible: true }).first().click();
        await page.getByRole('button', { name: 'Last 30 days' }).click();
        await expect(page).toHaveURL(/[?&]time=30d(?:&|$)/);

        // Act
        await page.goBack();

        // Assert
        await expect(page).not.toHaveURL(/[?&]time=30d(?:&|$)/);
        await expect.poll(() => getChipTitles(page)).toEqual(['Reference', 'Date']);
    });

    await test.step('the unsaved order survives a reload', async () => {
        // Arrange
        await pendingApiRequests.waitForPendingRequests();

        // Act
        await page.reload();

        // Assert
        await expect(page.getByRole('heading', { name: viewName })).toBeVisible({ timeout: 30_000 });
        await expect.poll(() => getChipTitles(page)).toEqual(['Reference', 'Date']);
        await expect(page.getByLabel('Unsaved view changes')).toBeVisible();
    });

    await test.step('saving stores the order with the view', async () => {
        // Arrange
        await openViewMenu(page);

        // Act
        await page.getByRole('menuitem', { exact: true, name: 'Save' }).click();
        await expect(page.getByLabel('Unsaved view changes')).toBeHidden({ timeout: 30_000 });
        await pendingApiRequests.waitForPendingRequests();
        await page.reload();

        // Assert
        await expect(page.getByRole('heading', { name: viewName })).toBeVisible({ timeout: 30_000 });
        await expect.poll(() => getChipTitles(page)).toEqual(['Reference', 'Date']);
        await expect(page.getByLabel('Unsaved view changes')).toBeHidden();
    });

    await test.step('delete the view', async () => {
        // Arrange
        await openViewMenu(page);
        await page.getByRole('menuitem', { name: `Delete "${viewName}"` }).click();
        const dialog = page.getByRole('alertdialog', { name: 'Delete Saved View' });

        // Act
        await dialog.getByRole('button', { name: 'Delete' }).click();

        // Assert
        await expect(dialog).toBeHidden({ timeout: 30_000 });
    });
});

async function getChipTitles(page: Page): Promise<string[]> {
    return page
        .locator('[data-filter-chip]')
        .evaluateAll((chips) => chips.map((chip) => chip.querySelector('button')?.textContent?.trim().split(/\s+/)[0] ?? ''));
}

async function openViewMenu(page: Page): Promise<void> {
    await page.getByRole('button', { name: /^View/ }).filter({ visible: true }).first().click();
}

async function saveViewAs(page: Page, viewName: string): Promise<void> {
    await openViewMenu(page);
    await page.getByRole('menuitem', { name: 'Save As...' }).click();
    const dialog = page.getByRole('dialog', { name: 'Save View' });
    await dialog.getByLabel('Name', { exact: true }).fill(viewName);
    await dialog.getByRole('button', { name: 'Save' }).click();
    await expect(dialog).toBeHidden({ timeout: 30_000 });
    await expect(page.getByRole('heading', { name: viewName })).toBeVisible({ timeout: 30_000 });
}
