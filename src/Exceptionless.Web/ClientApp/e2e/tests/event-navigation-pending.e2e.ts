import { expect, test } from '../fixtures/e2e-test';
import { createRepresentativeEvent } from '../support/synthetic-event';

test('event navigation does not use the previous event while the next event loads', async ({ e2eApi, e2eScenario, page }) => {
    // Arrange
    const events = [];
    for (let index = 0; index < 5; index++) {
        const referenceId = `${e2eScenario.referenceId}-navigation-${index}`;
        await e2eApi.submitEvent(
            e2eScenario.projectId,
            e2eScenario.projectToken,
            createRepresentativeEvent({
                appUrl: e2eApi.environment.appUrl,
                message: e2eScenario.message,
                referenceId,
                runId: e2eApi.environment.runId
            })
        );
        events.push(await e2eApi.pollForEventByReference(e2eScenario.userToken, e2eScenario.projectId, referenceId));
    }
    // Assert
    expect(new Set(events.map((event) => event.stack_id)).size).toBe(1);

    // Arrange
    const current = events[2]!;
    const initialResponse = page.waitForResponse(
        (response) => response.url().includes(`/events/${current.id}?`) && response.url().includes('expected_stack_id')
    );
    await page.goto(`/stack/${current.stack_id}/event/${current.id}`);
    await (await initialResponse).finished();
    const older = page.getByRole('button', { name: 'Older event' });
    const newer = page.getByRole('button', { name: 'Newer event' });
    // Assert
    await expect(older).toBeEnabled();
    await expect(newer).toBeEnabled();

    // Arrange
    const initialUrl = page.url();
    const release = Promise.withResolvers<void>();
    let intercepted = false;
    await page.route(
        (url) => url.pathname.startsWith('/api/v2/events/') && !url.pathname.endsWith(`/${current.id}`) && url.searchParams.has('expected_stack_id'),
        async (route) => {
            intercepted = true;
            await release.promise;
            await route.continue();
        },
        { times: 1 }
    );

    // Act
    try {
        await older.click();

        // Assert
        await expect(page).not.toHaveURL(initialUrl);
        await expect.poll(() => intercepted).toBe(true);
        await expect(newer).toBeDisabled({ timeout: 3_000 });
    } finally {
        release.resolve();
    }

    // Assert
    await expect(newer).toBeEnabled();

    // Act
    await newer.click();

    // Assert
    await expect(page).toHaveURL(initialUrl);
});
