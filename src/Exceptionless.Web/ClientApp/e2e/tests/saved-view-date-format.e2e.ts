import { expect, test } from '../fixtures/e2e-test';
import { ExceptionlessE2EJourney } from '../support/exceptionless-journey';
import { getVisibleText } from '../support/page-helpers';

// German writes the day before the month and uses a 24-hour clock, so this also proves dates follow the browser.
test.use({ locale: 'de-DE', timezoneId: 'Europe/Berlin' });

test('a saved view keeps the date format chosen for a column', async ({ e2eApi, e2eScenario, page, request }) => {
    // Arrange
    const journey = ExceptionlessE2EJourney.fromScenario(page, e2eApi, e2eScenario);
    await journey.submitRepresentativeEvent();
    const slug = `e2e-date-format-${Date.now()}`;
    const response = await request.post(`/api/v2/organizations/${e2eScenario.organizationId}/saved-views`, {
        data: { name: slug, organization_id: e2eScenario.organizationId, slug, view_type: 'events' },
        headers: { Authorization: `Bearer ${e2eScenario.userToken}` }
    });
    expect(response.status(), await response.text()).toBe(201);
    const eventDate = page.locator('td time').first();
    await page.goto(`/event/${slug}`);
    await expect(getVisibleText(page, journey.message)).toBeVisible({ timeout: 30_000 });

    // Act
    await page.getByRole('button', { name: /^View/ }).filter({ visible: true }).first().click();
    await page.getByRole('menuitem', { name: 'Manage Columns...' }).click();
    const columnDialog = page.getByRole('dialog', { name: 'Column Picker' });
    await columnDialog.getByLabel('Date date format').click();
    await page.getByRole('option', { name: 'Full' }).click();
    await columnDialog.getByRole('button', { name: 'Done' }).click();
    await page.getByRole('button', { name: /^View/ }).filter({ visible: true }).first().click();
    const saveResponse = page.waitForResponse((candidate) => candidate.request().method() === 'PATCH' && candidate.url().includes('/api/v2/saved-views/'));
    await page.getByRole('menuitem', { exact: true, name: 'Save' }).click();
    const savedView = await (await saveResponse).json();
    await page.reload();

    // Assert
    expect(savedView.columns.date.format).toBe('full');
    await expect(eventDate).toContainText(/^\d{1,2}\. \p{L}+\.? \d{4}, \d{2}:\d{2}:\d{2}/u);
});
