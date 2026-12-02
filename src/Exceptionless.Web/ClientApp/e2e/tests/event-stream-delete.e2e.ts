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
        await page.goto(`/stream?project=${projectId}&time=all`);
        await waitForWebSocketConnection(page);
        const deletedRow = page.getByRole('row').filter({ hasText: deletedMessage });
        await expect(deletedRow).toBeVisible();
        await expect(page.getByRole('row').filter({ hasText: retainedMessage })).toBeVisible();

        // Act
        if (!pauseDuringRefresh) {
            await page.getByTitle('Pause streaming updates').click();
        }
        await setDocumentHidden(page, true);
        await page.waitForFunction(() => {
            const browser = window as Window & { __exceptionlessE2EWebSockets?: WebSocket[] };
            return browser.__exceptionlessE2EWebSockets?.some((socket) => socket.url.includes('/api/v2/push') && socket.readyState === WebSocket.CLOSED);
        });
        const deletePage = await context.newPage();
        try {
            await deletePage.goto(`/event?project=${projectId}&time=all`);
            await deletePage.getByRole('row').filter({ hasText: deletedMessage }).getByRole('checkbox', { name: 'Select row' }).check();
            await deletePage.getByRole('button', { exact: true, name: 'Actions' }).click();
            await deletePage.getByRole('menuitem', { exact: true, name: 'Delete Event' }).click();
            await deletePage.getByRole('alertdialog').getByRole('button', { exact: true, name: 'Delete Event' }).click();
            await expect(deletePage.getByRole('region', { name: 'Background tasks' })).toContainText('Completed · 1 processed', { timeout: 60_000 });
            await expect.poll(async () => (await e2eApi.getEventsByReference(userToken, projectId, deletedReference)).length).toBe(0);
            await expect(deletedRow).toBeVisible();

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
            await setDocumentHidden(page, false);
            await waitForWebSocketConnection(page);
            await expect(page.locator('html')).toHaveAttribute('data-stream-reconnected', '');
            if (pauseDuringRefresh) {
                await refreshRequested.promise;
                try {
                    await page.getByTitle('Pause streaming updates').click();
                    const refreshResponse = page.waitForResponse((response) => isStreamRefresh(new URL(response.url())));
                    releaseRefresh.resolve();
                    await (await refreshResponse).finished();
                } finally {
                    releaseRefresh.resolve();
                }
                await expect(deletedRow).toBeVisible();
            }
            await page.getByTitle('Resume streaming updates').click();

            // Assert
            await expect(deletedRow).toHaveCount(0);
            await expect(page.getByRole('row').filter({ hasText: retainedMessage })).toBeVisible();
        } finally {
            await deletePage.close();
        }
    });
}
