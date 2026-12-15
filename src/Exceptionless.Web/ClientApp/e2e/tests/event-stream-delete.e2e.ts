import { createReferenceId, expect, test } from '../fixtures/e2e-test';
import { seedRepresentativeEvent } from '../support/event-data';
import { installWebSocketTestHarness, setDocumentHidden, waitForWebSocketConnection } from '../support/web-socket';

test.use({ e2eUseGeneratedUser: true });

for (const pauseDuringRefresh of [false, true]) {
    test(`Stream drops an event deleted while disconnected when paused ${pauseDuringRefresh ? 'during refresh' : 'before reconnecting'}`, async ({
        context,
        e2eApi,
        e2eScenario,
        page
    }) => {
        // Arrange
        const deletedMessage = `Synthetic Stream delete ${e2eScenario.run}`;
        const retainedMessage = `Synthetic Stream retained ${e2eScenario.run}`;
        const deletedReference = createReferenceId(e2eScenario.run, '-deleted');
        const { projectId, projectToken, userToken } = e2eScenario;
        await seedRepresentativeEvent(e2eApi, userToken, { message: deletedMessage, projectId, projectToken, referenceId: deletedReference });
        await seedRepresentativeEvent(e2eApi, userToken, {
            message: retainedMessage,
            projectId,
            projectToken,
            referenceId: createReferenceId(e2eScenario.run, '-retained')
        });
        await installWebSocketTestHarness(page);
        const deletedRow = page.getByRole('row').filter({ hasText: deletedMessage });
        const retainedRow = page.getByRole('row').filter({ hasText: retainedMessage });

        // Act
        await page.goto(`/stream?project=${projectId}&time=all`);
        await waitForWebSocketConnection(page);

        // Assert
        await expect(deletedRow).toBeVisible();
        await expect(retainedRow).toBeVisible();

        // Arrange
        const deletePage = await context.newPage();
        const pauseButton = page.getByTitle('Pause streaming updates');
        try {
            // Act
            if (!pauseDuringRefresh) {
                await pauseButton.click();
            }
            await setDocumentHidden(page, true);
            await page.waitForFunction(() => {
                const browser = window as Window & { __exceptionlessE2ESseControllers?: unknown[]; __exceptionlessE2EWebSockets?: WebSocket[] };
                const sockets = browser.__exceptionlessE2EWebSockets?.filter((socket) => socket.url.includes('/api/v2/push'));
                return sockets?.every((socket) => socket.readyState === WebSocket.CLOSED) && !browser.__exceptionlessE2ESseControllers?.length;
            });
            await deletePage.goto(`/event?project=${projectId}&time=all`);
            await deletePage.getByRole('row').filter({ hasText: deletedMessage }).getByRole('checkbox', { name: 'Select row' }).check();
            await deletePage.getByRole('button', { exact: true, name: 'Actions' }).click();
            await deletePage.getByRole('menuitem', { exact: true, name: 'Delete Event' }).click();
            await deletePage.getByRole('alertdialog').getByRole('button', { exact: true, name: 'Delete Event' }).click();

            // Assert
            await expect(deletePage.getByRole('region', { name: 'Background tasks' })).toContainText('Completed · 1 processed', { timeout: 60_000 });
            await expect.poll(async () => (await e2eApi.getEventsByReference(userToken, projectId, deletedReference)).length).toBe(0);
            await expect(deletedRow).toBeVisible();

            // Arrange
            await page.evaluate(() =>
                document.addEventListener('refresh', () => document.documentElement.setAttribute('data-stream-reconnected', ''), { once: true })
            );
            const refreshRequested = Promise.withResolvers<void>();
            const releaseRefresh = Promise.withResolvers<void>();
            const isStreamRefresh = (url: URL) => /\/api\/v2\/organizations\/[^/]+\/events$/.test(url.pathname) && !url.searchParams.has('before');
            if (pauseDuringRefresh) {
                await page.route(
                    isStreamRefresh,
                    async (route) => {
                        refreshRequested.resolve();
                        await releaseRefresh.promise;
                        await route.continue();
                    },
                    { times: 1 }
                );
            }

            // Act
            await setDocumentHidden(page, false);
            await waitForWebSocketConnection(page);

            // Assert
            await expect(page.locator('html')).toHaveAttribute('data-stream-reconnected', '');

            if (pauseDuringRefresh) {
                // Arrange
                await refreshRequested.promise;

                // Act
                try {
                    await pauseButton.click();
                    const refreshResponse = page.waitForResponse((response) => isStreamRefresh(new URL(response.url())));
                    releaseRefresh.resolve();
                    await (await refreshResponse).finished();
                } finally {
                    releaseRefresh.resolve();
                }

                // Assert
                await expect(deletedRow).toBeVisible();
            }

            // Arrange
            const resumeButton = page.getByTitle('Resume streaming updates');

            // Act
            await resumeButton.click();

            // Assert
            await expect(deletedRow).toHaveCount(0);
            await expect(retainedRow).toBeVisible();
        } finally {
            await deletePage.close();
        }
    });
}
