import { expect, test } from '../fixtures/e2e-test';
import { createRepresentativeEvent } from '../support/synthetic-event';

test.use({ e2eUseGeneratedUser: true });

for (const kind of ['event', 'stack'] as const) {
    test(`selecting all matching ${kind}s takes effect while the count refreshes`, async ({ e2eApi, e2eScenario, page }) => {
        // Arrange
        for (let index = 0; index < 5; index++) {
            const referenceId = `${e2eScenario.referenceId}-pending-${index}`;
            await e2eApi.submitEvent(
                e2eScenario.projectId,
                e2eScenario.projectToken,
                createRepresentativeEvent({
                    appUrl: e2eApi.environment.appUrl,
                    message: `${e2eScenario.message} ${referenceId}`,
                    referenceId,
                    runId: e2eApi.environment.runId
                })
            );
            await e2eApi.pollForEventByReference(e2eScenario.userToken, e2eScenario.projectId, referenceId);
        }
        await page.goto(`/${kind}?project=${e2eScenario.projectId}&time=all&limit=2`);
        const table = page.locator('table:has(thead [role="checkbox"])').first();
        await table.getByRole('checkbox', { name: 'Select row' }).nth(1).waitFor({ state: 'visible', timeout: 30_000 });
        const isCountRequest = (url: URL) =>
            url.pathname === `/api/v2/organizations/${e2eScenario.organizationId}/events` && url.searchParams.get('limit') === '1';
        const initialCount = page.waitForResponse((response) => isCountRequest(new URL(response.url())) && response.status() === 200);
        await table.getByRole('checkbox', { name: 'Select all rows' }).click();
        await (await initialCount).finished();
        const selectAll = page.getByRole('button', { name: `Select all 5 ${kind}s matching this filter` });
        await selectAll.waitFor({ state: 'visible' });
        const countStarted = Promise.withResolvers<void>();
        const countReleased = Promise.withResolvers<void>();
        await page.route(
            isCountRequest,
            async (route) => {
                countStarted.resolve();
                await countReleased.promise;
                await route.continue();
            },
            { times: 1 }
        );
        const countResponse = page.waitForResponse((response) => isCountRequest(new URL(response.url())) && response.status() === 200);

        // Act
        let selectionText: null | string;
        let dialogText: null | string;
        try {
            await selectAll.click();
            await countStarted.promise;
            await page.getByRole('button', { name: 'Actions' }).click();
            await page.getByRole('menuitem', { name: kind === 'event' ? 'Delete' : 'Mark Ignored' }).click();
            const dialog = page.getByRole('alertdialog');
            await dialog.waitFor({ state: 'visible' });
            dialogText = await dialog.textContent();
            await dialog.getByRole('button', { name: 'Cancel' }).click();
            const selectionStatus = page.getByRole('status').filter({ hasText: `All 5 ${kind}s are selected` });
            await selectionStatus.waitFor({ state: 'visible', timeout: 3_000 });
            selectionText = await selectionStatus.textContent();
            await page.getByRole('button', { name: 'Clear selection' }).click();
        } finally {
            countReleased.resolve();
        }
        await (await countResponse).finished();

        // Assert
        expect(selectionText).toContain(`All 5 ${kind}s are selected`);
        expect(dialogText).toContain(`About 5 ${kind}s match this filter`);
        await expect(page.getByRole('button', { name: 'Clear selection' })).toBeHidden();
        await expect(table.getByRole('checkbox', { name: 'Select all rows' })).not.toBeChecked();
    });
}
