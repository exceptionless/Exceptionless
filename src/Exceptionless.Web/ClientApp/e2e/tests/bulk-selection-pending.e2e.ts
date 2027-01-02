import { expect, test } from '../fixtures/e2e-test';
import { createRepresentativeEvent } from '../support/synthetic-event';

test.use({ e2eUseGeneratedUser: true });

for (const kind of ['event', 'stack'] as const) {
    test(`selecting all matching ${kind}s takes effect while the count refreshes`, async ({ e2eApi, e2eScenario, page }) => {
        // Arrange
        // Ids in a message don't split stacks, so each event names a different problem to get one stack per event.
        const problems = ['alpha', 'bravo', 'charlie', 'delta', 'echo'];
        for (const [index, problem] of problems.entries()) {
            const referenceId = `${e2eScenario.referenceId}-pending-${index}`;
            await e2eApi.submitEvent(
                e2eScenario.projectId,
                e2eScenario.projectToken,
                createRepresentativeEvent({
                    appUrl: e2eApi.environment.appUrl,
                    message: `${e2eScenario.message} ${referenceId} ${problem}`,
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
        const selectAll = page.getByRole('button', { name: `Select all ~5 ${kind}s matching this filter` });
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
        const clearSelection = page.getByRole('button', { name: 'Clear selection' });
        const selectionStatus = page.getByRole('status').filter({ has: clearSelection });
        const dialog = page.getByRole('alertdialog');

        // Act
        try {
            await selectAll.click();
            await countStarted.promise;
            await page.getByRole('button', { name: 'Actions' }).click();
            await page.getByRole('menuitem', { name: kind === 'event' ? 'Delete' : 'Ignored' }).click();

            // Assert
            const title = kind === 'event' ? 'Delete Matching Events' : 'Mark Matching Stacks Ignored';
            await expect(dialog.getByRole('heading', { name: title })).toBeVisible({ timeout: 3_000 });
            await expect(dialog).toContainText(new RegExp(`~5\\s+${kind}s match this filter`));

            // Act
            await dialog.getByRole('button', { name: 'Cancel' }).click();

            // Assert
            await expect(selectionStatus).toContainText(new RegExp(`All\\s+~5\\s+${kind}s matching this filter\\s+selected`));

            // Act
            await clearSelection.click();
        } finally {
            countReleased.resolve();
            await (await countResponse).finished();
        }

        // Assert
        await expect(clearSelection).toBeHidden();
        await expect(table.getByRole('checkbox', { name: 'Select all rows' })).not.toBeChecked();
    });
}
