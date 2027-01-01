import { expect, test } from '../fixtures/e2e-test';
import { openStackDetail } from '../support/api-request-monitor';

test('a suggested duplicate can be kept instead of the open stack, and the merge undone', async ({ e2eApi, e2eScenario, page }) => {
    // Arrange
    const { projectId, projectToken, referenceId, userToken } = e2eScenario;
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

    const pageErrors: Error[] = [];
    page.on('pageerror', (error) => pageErrors.push(error));
    await openStackDetail(page, `/stack/${events[0]!.stack_id}`, projectId);

    // Act
    await page.getByRole('alert').filter({ hasText: 'This might be the same problem' }).getByRole('button', { name: 'Merge' }).click();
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
