import { ProblemDetails } from '@foundatiofx/fetchclient';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { Webhook } from '#features/webhooks/models.ts';

const toast = vi.hoisted(() => ({ error: vi.fn(), success: vi.fn() }));
const sendTest = vi.hoisted(() => vi.fn());

vi.mock('#features/webhooks/api.svelte.ts', () => ({
    deleteWebhook: () => ({ isPending: false, mutateAsync: vi.fn() }),
    testWebhook: () => ({ isPending: false, mutateAsync: sendTest })
}));
vi.mock('svelte-sonner', () => ({ toast }));

import { upgradeRequiredDialog } from '#features/billing/upgrade-required.svelte.ts';

import WebhookActionsCell from './webhook-actions-cell.svelte';

const webhook = { id: 'webhook-id', organization_id: 'organization-id', url: 'https://example.com/webhook' } as Webhook;

describe('WebhookActionsCell', () => {
    beforeEach(() => {
        sendTest.mockReset();
        toast.error.mockClear();
        toast.success.mockClear();
        upgradeRequiredDialog.reset();
    });

    afterEach(async () => {
        cleanup();
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    it.each([
        { expected: 'Test sent. The webhook URL responded with status code 204.', kind: 'success' as const, status_code: 204 },
        { expected: 'Test failed. The webhook URL responded with status code 400.', kind: 'error' as const, status_code: 400 },
        { expected: 'The webhook URL could not be reached or did not respond within 5 seconds.', kind: 'error' as const, status_code: null }
    ])('reports status code $status_code as $kind', async ({ expected, kind, status_code }) => {
        // Arrange
        sendTest.mockResolvedValue({ status_code });
        render(WebhookActionsCell, { props: { webhook } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Open menu' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: 'Send Test' }));

        // Assert
        await waitFor(() => expect(toast[kind]).toHaveBeenCalledWith(expected));
        expect(toast[kind === 'success' ? 'error' : 'success']).not.toHaveBeenCalled();
    });

    it('opens the upgrade dialog when the plan does not include webhooks', async () => {
        // Arrange
        const problem = new ProblemDetails();
        problem.status = 426;
        sendTest.mockRejectedValue(problem);
        render(WebhookActionsCell, { props: { webhook } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Open menu' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: 'Send Test' }));

        // Assert
        await waitFor(() => expect(upgradeRequiredDialog.open).toBe(true));
        expect(upgradeRequiredDialog.organizationId).toBe('organization-id');
        expect(toast.error).not.toHaveBeenCalled();
    });
});
