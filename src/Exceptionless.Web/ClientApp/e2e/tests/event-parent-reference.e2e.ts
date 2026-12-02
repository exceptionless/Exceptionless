import { createReferenceId, expect, test } from '../fixtures/e2e-test';

for (const premium of [false, true]) {
    test(`parent navigation includes related events on ${premium ? 'a premium' : 'the free'} plan`, async ({ e2eApi, e2eScenario, page, request }) => {
        // Arrange
        const { organizationId, projectId, projectToken, run, userToken } = e2eScenario;
        const headers = { Authorization: `Bearer ${userToken}` };
        const projectEventsUrl = `/api/v2/projects/${projectId}/events`;
        const parent = createReferenceId(run, '-parent');
        const child = createReferenceId(run, '-child');
        if (premium) {
            const plan = await request.post('/api/v2/admin/change-plan', {
                headers,
                params: { organizationId, planId: 'EX_UNLIMITED' }
            });
            expect(plan.status()).toBe(200);
            expect((await plan.json()).success).toBe(true);
        }

        for (const referenceId of [parent, child]) {
            await e2eApi.submitEvent(projectId, projectToken, {
                data: referenceId === child ? { '@ref:parent': parent } : {},
                message: referenceId,
                reference_id: referenceId,
                source: 'parent-navigation',
                type: 'log'
            });
            await e2eApi.pollForEventByReference(userToken, projectId, referenceId);
        }

        // Act
        const scoped = await request.get(`${projectEventsUrl}/by-ref/${parent}`, { headers });
        const global = await request.get(`/api/v2/events/by-ref/${parent}`, { headers });
        const direct = await request.get(projectEventsUrl, { headers, params: { filter: `reference:${parent}`, time: 'all' } });
        await page.goto(`/event/by-ref/${child}`);
        await page.getByRole('link', { exact: true, name: parent }).click();

        // Assert
        const references = (events: Array<{ reference_id: string }>) => events.map((event) => event.reference_id).sort();
        expect(scoped.status()).toBe(200);
        expect(global.status()).toBe(200);
        expect(direct.status()).toBe(200);
        expect(references(await scoped.json())).toEqual([child, parent]);
        expect(references(await global.json())).toEqual([child, parent]);
        expect(references(await direct.json())).toEqual([parent]);
        await expect(page.getByRole('link', { name: 'Open Event' })).toHaveCount(2);

        // Act
        await page.getByRole('link', { name: 'View In Events' }).click();

        // Assert
        await expect(page.getByRole('row').filter({ hasText: parent })).toBeVisible();
        await expect(page.getByRole('row').filter({ hasText: child })).toBeVisible();
    });
}
