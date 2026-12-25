import { createReferenceId, expect, test } from '../fixtures/e2e-test';
import { seedRepresentativeEvent } from '../support/event-data';

test('paused Stream keeps an event deleted in another tab hidden after it resumes', async ({ context, e2eApi, e2eScenario, page }) => {
    // Arrange
    const { projectId, projectToken, run, userToken } = e2eScenario;
    const seedEvent = async (name: string) => {
        const message = `Stream ${name} ${run}`;
        await seedRepresentativeEvent(e2eApi, userToken, { message, projectId, projectToken, referenceId: createReferenceId(run, `-${name}`) });
        return message;
    };
    const deletedMessage = await seedEvent('deleted');
    const retainedMessage = await seedEvent('retained');
    const deletedRow = page.getByRole('row').filter({ hasText: deletedMessage });

    // Act
    await page.goto('/stream');

    // Assert
    await expect(deletedRow).toBeVisible();

    // Arrange
    await page.getByTitle('Pause streaming updates').click();
    const deletePage = await context.newPage();
    await deletePage.goto('/event?time=all');

    // Act
    await deletePage.getByRole('row').filter({ hasText: deletedMessage }).getByRole('checkbox', { name: 'Select row' }).check();
    await deletePage.getByRole('button', { exact: true, name: 'Actions' }).click();
    await deletePage.getByRole('menuitem', { exact: true, name: 'Delete Event' }).click();
    await deletePage.getByRole('alertdialog').getByRole('button', { exact: true, name: 'Delete Event' }).click();

    // Assert
    await expect(deletedRow).toHaveCount(0, { timeout: 60_000 });

    // Arrange
    const newMessage = await seedEvent('new');

    // Act
    await page.getByTitle('Resume streaming updates').click();

    // Assert
    await expect(page.getByRole('row').filter({ hasText: newMessage })).toBeVisible();
    await expect(page.getByRole('row').filter({ hasText: retainedMessage })).toBeVisible();
    await expect(deletedRow).toHaveCount(0);
});
