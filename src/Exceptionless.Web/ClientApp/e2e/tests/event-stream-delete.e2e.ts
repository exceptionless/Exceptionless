import { createReferenceId, expect, test } from '../fixtures/e2e-test';
import { seedRepresentativeEvent } from '../support/event-data';
import { installWebSocketTestHarness, setDocumentHidden, waitForWebSocketConnection, waitForWebSocketDisconnection } from '../support/web-socket';

test.use({ e2eUseGeneratedUser: true });

test('paused Stream drops an event deleted in another tab when it resumes', async ({ context, e2eApi, e2eScenario, page }) => {
    // Arrange
    const deletedMessage = `Synthetic Stream delete ${e2eScenario.run}`;
    const retainedMessage = `Synthetic Stream retained ${e2eScenario.run}`;
    const deletedReference = createReferenceId(e2eScenario.run, '-deleted');
    const { projectId, projectToken, userToken } = e2eScenario;
    await seedRepresentativeEvent(e2eApi, userToken, {
        message: deletedMessage,
        projectId,
        projectToken,
        referenceId: deletedReference
    });
    await seedRepresentativeEvent(e2eApi, userToken, {
        message: retainedMessage,
        projectId,
        projectToken,
        referenceId: createReferenceId(e2eScenario.run, '-retained')
    });
    // Drop the delayed delete notification, so only the reconnect can tell the Stream about the deletion.
    await installWebSocketTestHarness(page, { ignoreServerMessages: true });
    const deletedRow = page.getByRole('row').filter({ hasText: deletedMessage });
    const retainedRow = page.getByRole('row').filter({ hasText: retainedMessage });

    // Act
    await page.goto('/stream');
    await waitForWebSocketConnection(page);

    // Assert
    await expect(deletedRow).toBeVisible();
    await expect(retainedRow).toBeVisible();

    // Arrange
    await page.getByTitle('Pause streaming updates').click();
    await setDocumentHidden(page, true);
    await waitForWebSocketDisconnection(page);
    const deletePage = await context.newPage();

    // Act
    await deletePage.goto(`/event?project=${projectId}&time=all`);
    await deletePage.getByRole('row').filter({ hasText: deletedMessage }).getByRole('checkbox', { name: 'Select row' }).check();
    await deletePage.getByRole('button', { exact: true, name: 'Actions' }).click();
    await deletePage.getByRole('menuitem', { exact: true, name: 'Delete Event' }).click();
    await deletePage.getByRole('alertdialog').getByRole('button', { exact: true, name: 'Delete Event' }).click();

    // Assert
    await expect(deletePage.getByRole('region', { name: 'Background tasks' })).toContainText('Completed · 1 processed', { timeout: 60_000 });
    await expect.poll(() => e2eApi.getEventsByReference(userToken, projectId, deletedReference)).toHaveLength(0);

    // Act
    await setDocumentHidden(page, false);
    await waitForWebSocketConnection(page);

    // Assert
    await expect(deletedRow).toBeVisible();

    // Act
    await page.getByTitle('Resume streaming updates').click();

    // Assert
    await expect(deletedRow).toHaveCount(0);
    await expect(retainedRow).toBeVisible();
});
