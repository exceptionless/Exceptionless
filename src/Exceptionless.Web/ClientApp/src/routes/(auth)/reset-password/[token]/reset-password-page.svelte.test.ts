import { FetchClient } from '@foundatiofx/fetchclient';
import { render, screen, waitFor } from '@testing-library/svelte';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import ResetPasswordPage from './+page.svelte';

const mocks = vi.hoisted(() => ({
    fetch: vi.fn<typeof fetch>(),
    goto: vi.fn()
}));

vi.mock('$app/navigation', () => ({ goto: mocks.goto }));
vi.mock('$app/paths', () => ({ resolve: (path: string) => path.replace('/(auth)', '') }));
vi.mock('$app/state', () => ({ page: { params: { token: 'reset-token' }, url: new URL('http://localhost/reset-password/reset-token?cancel=true') } }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({
    ...(await importOriginal<typeof import('@foundatiofx/fetchclient')>()),
    // Use the real client so its error handling decides what counts as a failed request.
    useFetchClient: () => new FetchClient({ baseUrl: 'http://localhost/api/v2/', fetch: mocks.fetch })
}));

describe('password reset cancellation', () => {
    beforeEach(() => {
        vi.resetAllMocks();
    });

    it.each([
        ['the connection is lost', () => mocks.fetch.mockRejectedValueOnce(new TypeError('Failed to fetch'))],
        ['the API fails', () => mocks.fetch.mockResolvedValueOnce(new Response(null, { status: 500 }))]
    ])('shows an error instead of going to login when %s', async (_name, failRequest) => {
        // Arrange
        failRequest();

        // Act
        render(ResetPasswordPage);

        // Assert
        expect(await screen.findByRole('alert')).toBeVisible();
        expect(mocks.goto).not.toHaveBeenCalled();
    });

    it('cancels again and goes to login when the user tries again', async () => {
        // Arrange
        mocks.fetch.mockRejectedValueOnce(new TypeError('Failed to fetch')).mockResolvedValue(new Response(null, { status: 200 }));
        render(ResetPasswordPage);
        const retry = await screen.findByRole('button', { name: 'Try Again' });

        // Act
        await userEvent.dblClick(retry);

        // Assert
        await waitFor(() => expect(mocks.goto).toHaveBeenCalledExactlyOnceWith('/login'));
        const cancelUrl = 'http://localhost/api/v2/auth/cancel-reset-password/reset-token';
        expect(mocks.fetch.mock.calls.map(([request]) => (request as Request).url)).toEqual([cancelUrl, cancelUrl]);
    });
});
