import { createReferenceId, expect, test } from '../fixtures/e2e-test';

test('parent link lists the related events on the free plan when the parent was never sent', async ({ e2eApi, e2eScenario, page, request }) => {
    // Arrange
    const { organizationId, projectId, projectToken, run, userToken } = e2eScenario;
    // Local organizations start on the unlimited plan.
    const planChange = await request.post('/api/v2/admin/change-plan', {
        headers: { Authorization: `Bearer ${userToken}` },
        params: { organizationId, planId: 'EX_FREE' }
    });
    expect(await planChange.json()).toMatchObject({ success: true });

    const parent = createReferenceId(run, '-parent');
    const child = createReferenceId(run, '-child');
    await e2eApi.submitEvent(projectId, projectToken, {
        data: { '@ref:parent': parent },
        message: child,
        reference_id: child,
        type: 'log'
    });
    await e2eApi.pollForEventByReference(userToken, projectId, child);
    await page.goto(`/event/by-ref/${child}`);

    // Act
    await page.getByRole('link', { exact: true, name: parent }).click();

    // Assert
    await expect(page.getByText('No event has this reference ID. Showing events that name it as their parent.')).toBeVisible();
    await expect(page.getByText(child)).toBeVisible();
});
