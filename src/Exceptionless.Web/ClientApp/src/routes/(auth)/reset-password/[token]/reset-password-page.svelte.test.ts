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
        ['the API rejects the token', () => mocks.fetch.mockResolvedValueOnce(new Response(null, { status: 400 }))],
        ['the API fails', () => mocks.fetch.mockResolvedValueOnce(new Response(null, { status: 500 }))]
    ])('keeps the token and offers a retry when %s', async (_name, failFirstRequest) => {
        // Arrange
        failFirstRequest();
        mocks.fetch.mockResolvedValue(new Response(null, { status: 200 }));

        // Act
        render(ResetPasswordPage);
        const retry = await screen.findByRole('button', { name: 'Try Again' });

        // Assert
        expect(mocks.goto).not.toHaveBeenCalled();
        expect(screen.getByRole('alert')).toBeVisible();
        expect(screen.getByRole('link', { name: 'Back to Login' })).toHaveAttribute('href', '/login');

        // Act
        await userEvent.dblClick(retry);

        // Assert
        await waitFor(() => expect(mocks.goto).toHaveBeenCalledExactlyOnceWith('/login'));
        const cancelUrl = 'http://localhost/api/v2/auth/cancel-reset-password/reset-token';
        expect(mocks.fetch.mock.calls.map(([request]) => (request as Request).url)).toEqual([cancelUrl, cancelUrl]);
    });

    it('does not navigate when the response arrives after the user left the page', async () => {
        // Arrange
        const response = Promise.withResolvers<Response>();
        mocks.fetch.mockReturnValueOnce(response.promise);
        const { unmount } = render(ResetPasswordPage);
        await waitFor(() => expect(mocks.fetch).toHaveBeenCalledOnce());

        // Act
        unmount();
        response.resolve(new Response(null, { status: 200 }));
        // Let the page finish handling the response.
        await new Promise((resolve) => setTimeout(resolve));

        // Assert
        expect(mocks.goto).not.toHaveBeenCalled();
    });
});
