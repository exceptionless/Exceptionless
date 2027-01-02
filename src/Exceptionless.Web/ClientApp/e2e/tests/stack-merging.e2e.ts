import type { E2EApiClient } from '../fixtures/api-client';
import type { E2EScenario } from '../fixtures/e2e-test';

import { expect, test } from '../fixtures/e2e-test';
import { openStackDetail } from '../support/api-request-monitor';

test('a suggested duplicate can be kept instead of the open stack, and the merge undone', async ({ e2eApi, e2eScenario, page }) => {
    // Arrange
    const stackId = await submitDuplicates(e2eApi, e2eScenario);
    const pageErrors: Error[] = [];
    page.on('pageerror', (error) => pageErrors.push(error));
    await openStackDetail(page, `/stack/${stackId}`, e2eScenario.projectId);

    // Act
    await page.getByRole('button', { name: 'Possible duplicate' }).click();
    await page.getByRole('button', { name: 'Merge with' }).click();
    const dialog = page.getByRole('dialog', { name: 'Merge 2 Stacks' });
    await dialog.getByRole('radio').last().click();
    await dialog.getByRole('button', { name: 'Merge 2 Stacks' }).click();
    await expect(dialog).toBeHidden();
    const merged = page.getByRole('button', { name: '1 merged' });
    await expect(merged).toBeVisible();
    await page.getByRole('button', { exact: true, name: 'Undo' }).click();

    // Assert
    await expect(page.getByText('The stacks are separate again.')).toBeVisible();
    await expect(merged).toBeHidden();
    expect(pageErrors).toEqual([]);
});

for (const [device, viewport] of Object.entries({ desktop: { height: 900, width: 1280 }, phone: { height: 812, width: 375 } })) {
    test(`a suggested duplicate that loads late does not move the page on a ${device}`, async ({ e2eApi, e2eScenario, page }) => {
        // Arrange
        const stackId = await submitDuplicates(e2eApi, e2eScenario);
        const grouping = Promise.withResolvers<void>();
        await page.route(`**/stacks/${stackId}/grouping`, async (route) => {
            await grouping.promise;
            await route.continue();
        });
        await page.setViewportSize(viewport);
        await openStackDetail(page, `/stack/${stackId}`, e2eScenario.projectId);
        const eventTabs = page.getByRole('tablist');
        await expect(eventTabs).toBeVisible();
        const before = await eventTabs.boundingBox();

        // Act
        grouping.resolve();
        await expect(page.getByRole('button', { name: 'Possible duplicate' })).toBeVisible();

        // Assert
        expect(await eventTabs.boundingBox()).toEqual(before);
    });
}

/** Submits the same problem from two methods, and returns the stack of the first one. */
async function submitDuplicates(e2eApi: E2EApiClient, { projectId, projectToken, referenceId, userToken }: E2EScenario): Promise<string> {
    const events = [];
    for (const method of ['Place', 'Retry']) {
        const reference = `${referenceId}-${method}`;
        await e2eApi.submitEvent(projectId, projectToken, {
            data: {
                '@error': {
                    message: 'The payment provider is not answering',
                    stack_trace: [{ declaring_namespace: 'Acme.Orders', declaring_type: 'OrderService', name: method }],
                    type: 'Acme.Payments.PaymentException'
                }
            },
            reference_id: reference,
            type: 'error'
        });
        events.push(await e2eApi.pollForEventByReference(userToken, projectId, reference));
    }

    return events[0]!.stack_id;
}
