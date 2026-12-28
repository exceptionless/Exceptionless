import { createReferenceId, expect, test } from '../fixtures/e2e-test';
import { seedRepresentativeEvent } from '../support/event-data';

test('event navigation is disabled until the selected event loads', async ({ e2eApi, e2eScenario, page }) => {
    // Arrange
    const { message, projectId, projectToken, run, userToken } = e2eScenario;
    const seedEvent = (suffix: string) =>
        seedRepresentativeEvent(e2eApi, userToken, { message, projectId, projectToken, referenceId: createReferenceId(run, suffix) });
    const olderEvent = await seedEvent('-older');
    const currentEvent = await seedEvent('-current');
    await seedEvent('-newer');

    const currentPath = `/stack/${currentEvent.stack_id}/event/${currentEvent.id}`;
    const olderPath = `/stack/${currentEvent.stack_id}/event/${olderEvent.id}`;
    const older = page.getByRole('button', { name: 'Older event' });
    const newer = page.getByRole('button', { name: 'Newer event' });
    await page.goto(currentPath);
    await newer.click({ trial: true });

    const isOlderEventRequest = (url: URL) => url.pathname === `/api/v2/events/${olderEvent.id}` && url.searchParams.has('expected_stack_id');
    const release = Promise.withResolvers<void>();
    await page.route(
        isOlderEventRequest,
        async (route) => {
            await release.promise;
            await route.continue();
        },
        { times: 1 }
    );

    try {
        // Act
        await Promise.all([page.waitForRequest((request) => isOlderEventRequest(new URL(request.url()))), older.click()]);

        // Assert
        await expect(page).toHaveURL(olderPath);
        await expect(older).toBeDisabled();
        await expect(newer).toBeDisabled();
    } finally {
        release.resolve();
    }

    await test.step('navigate back once the selected event has loaded', async () => {
        await expect(newer).toBeEnabled();
        await newer.click();
        await expect(page).toHaveURL(currentPath);
    });
});
