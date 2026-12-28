import { FetchClient } from '@foundatiofx/fetchclient';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const { accessToken, goto, postJSON, toastError, useFetchClient } = vi.hoisted(() => ({
    accessToken: { current: null as null | string },
    goto: vi.fn(),
    postJSON: vi.fn(),
    toastError: vi.fn(),
    useFetchClient: vi.fn()
}));

vi.mock('$app/navigation', () => ({ goto }));
vi.mock('$app/paths', () => ({ resolve: (path: string) => path }));
vi.mock('$app/state', () => ({ page: {} }));
vi.mock('$app/env/public', () => ({
    PUBLIC_ENABLE_ACCOUNT_CREATION: 'true',
    PUBLIC_GITHUB_APPID: '',
    PUBLIC_GOOGLE_APPID: '',
    PUBLIC_MICROSOFT_APPID: 'microsoft-client-id',
    PUBLIC_SLACK_APPID: ''
}));
vi.mock('#features/navigation/redirect.ts', () => ({ gotoRedirect: goto }));
vi.mock('@foundatiofx/fetchclient', async (importOriginal) => ({ ...(await importOriginal<object>()), useFetchClient }));
vi.mock('svelte-sonner', () => ({ toast: { error: toastError } }));
vi.mock('./api.svelte', () => ({}));
vi.mock('./state.svelte', () => ({ accessToken }));
vi.mock('./validators', () => ({ validateEmailAvailability: vi.fn() }));

import { microsoftLogin } from './index.svelte';

describe('microsoftLogin', () => {
    const popup = { close: vi.fn(), closed: false, focus: vi.fn(), location: new URL('https://login.microsoftonline.com/') };
    const open = vi.fn<(url: string) => typeof popup>().mockReturnValue(popup);

    beforeEach(() => {
        vi.useFakeTimers();
        vi.clearAllMocks();
        accessToken.current = null;
        popup.location = new URL('https://login.microsoftonline.com/');
        postJSON.mockResolvedValue({ data: { token: 'session-token' }, ok: true });
        useFetchClient.mockReturnValue({ postJSON });
        vi.stubGlobal('window', { location: new URL('http://localhost:7131/login'), open, outerHeight: 900, outerWidth: 1200, screenX: 0, screenY: 0 });
    });

    afterEach(() => {
        vi.useRealTimers();
        vi.unstubAllGlobals();
        vi.restoreAllMocks();
    });

    it('waits for the callback without logging expected cross-origin access errors', async () => {
        // Arrange
        vi.stubGlobal('crypto', { randomUUID: () => 'synthetic-state' });
        const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {});
        const blockedRead = vi.spyOn(popup.location, 'href', 'get').mockImplementation(() => {
            throw new DOMException('Synthetic cross-origin popup read', 'SecurityError');
        });

        // Act
        const login = microsoftLogin();
        await vi.advanceTimersByTimeAsync(1000);
        const exchangesBeforeCallback = postJSON.mock.calls.length;
        popup.location = new URL('http://localhost:7131/?code=synthetic-code&state=synthetic-state');
        await vi.advanceTimersByTimeAsync(500);
        await login;

        // Assert
        expect(blockedRead).toHaveBeenCalledTimes(2);
        expect(consoleError).not.toHaveBeenCalled();
        expect(exchangesBeforeCallback).toBe(0);
        expect(postJSON).toHaveBeenCalledOnce();
        expect(popup.close).toHaveBeenCalledOnce();
    });

    it.each([new DOMException('Synthetic unrelated DOM error', 'InvalidStateError'), Object.assign(new Error('Synthetic error'), { name: 'SecurityError' })])(
        'logs an unexpected popup error (%s)',
        async (error) => {
            // Arrange
            vi.stubGlobal('crypto', { randomUUID: () => 'synthetic-state' });
            const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {});
            vi.spyOn(popup.location, 'href', 'get').mockImplementationOnce(() => {
                throw error;
            });

            // Act
            const login = microsoftLogin();
            await vi.advanceTimersByTimeAsync(500);
            popup.location = new URL('http://localhost:7131/?code=synthetic-code&state=synthetic-state');
            await vi.advanceTimersByTimeAsync(500);
            await login;

            // Assert
            expect(consoleError).toHaveBeenCalledExactlyOnceWith(error);
        }
    );

    it.each([true, false])('validates state and preserves invitation and redirect with randomUUID available: %s', async (hasRandomUUID) => {
        const getRandomValues = vi.fn((bytes: Uint8Array) => bytes.fill(10));
        vi.stubGlobal('crypto', { getRandomValues, randomUUID: hasRandomUUID ? () => 'oauth-state' : undefined });

        const login = microsoftLogin({ inviteToken: 'invitation-token', redirectUrl: '/organization/invited' });
        const authorizationUrl = new URL(open.mock.calls[0]![0]);
        expect(authorizationUrl.origin + authorizationUrl.pathname).toBe('https://login.microsoftonline.com/common/oauth2/v2.0/authorize');
        expect(authorizationUrl.searchParams.get('client_id')).toBe('microsoft-client-id');
        expect(authorizationUrl.searchParams.get('scope')).toBe('User.Read');
        expect(authorizationUrl.searchParams.get('response_type')).toBe('code');
        expect(authorizationUrl.searchParams.get('redirect_uri')).toBe('http://localhost:7131');
        const state = authorizationUrl.searchParams.get('state');
        expect(state).toBe(hasRandomUUID ? 'oauth-state' : '0a'.repeat(16));

        popup.location = new URL(`http://localhost:7131/?code=authorization-code&state=${state}`);
        await vi.advanceTimersByTimeAsync(500);
        await login;

        expect(postJSON).toHaveBeenCalledExactlyOnceWith(
            'auth/microsoft',
            {
                clientId: 'microsoft-client-id',
                code: 'authorization-code',
                inviteToken: 'invitation-token',
                redirectUri: 'http://localhost:7131',
                state
            },
            { expectedStatusCodes: [401, 403, 409, 422] }
        );
        expect(accessToken.current).toBe('session-token');
        expect(goto).toHaveBeenCalledExactlyOnceWith('/organization/invited');
        expect(popup.close).toHaveBeenCalledOnce();
    });

    it('signs in without sending the existing session', async () => {
        // Arrange
        vi.stubGlobal('crypto', { randomUUID: () => 'expected-state' });
        accessToken.current = 'existing-session';

        // Act
        const login = microsoftLogin();
        popup.location = new URL('http://localhost:7131/?code=authorization-code&state=expected-state');
        await vi.advanceTimersByTimeAsync(500);
        await login;

        // Assert
        const [fetchClientOptions] = useFetchClient.mock.calls[0]! as [{ accessTokenFunc: () => null | string }];
        expect(fetchClientOptions.accessTokenFunc()).toBeNull();
        expect(postJSON).toHaveBeenCalledOnce();
    });

    it('links with the existing session', async () => {
        // Arrange
        vi.stubGlobal('crypto', { randomUUID: () => 'expected-state' });
        accessToken.current = 'existing-session';

        // Act
        const login = microsoftLogin({ linkToCurrentUser: true });
        popup.location = new URL('http://localhost:7131/?code=authorization-code&state=expected-state');
        await vi.advanceTimersByTimeAsync(500);
        await login;

        // Assert
        expect(useFetchClient).toHaveBeenCalledExactlyOnceWith(undefined);
        expect(postJSON).toHaveBeenCalledOnce();
    });

    it.each([
        [{ status: 403, title: 'Account Creation is currently disabled' }, 'Account Creation is currently disabled'],
        [undefined, 'Unable to sign in. Please try again.']
    ])('displays an unsuccessful exchange without changing the session', async (problem, message) => {
        vi.stubGlobal('crypto', { randomUUID: () => 'expected-state' });
        accessToken.current = 'existing-session';
        postJSON.mockResolvedValue({ ok: false, problem });
        const login = microsoftLogin();
        popup.location = new URL('http://localhost:7131/?code=authorization-code&state=expected-state');
        await vi.advanceTimersByTimeAsync(500);
        await login;

        expect(toastError).toHaveBeenCalledExactlyOnceWith(message);
        expect(accessToken.current).toBe('existing-session');
        expect(goto).not.toHaveBeenCalled();
        expect(popup.close).toHaveBeenCalledOnce();
    });

    it('displays the 403 with the application error callback enabled', async () => {
        const message = 'Account Creation is currently disabled';
        const client = new FetchClient({
            baseUrl: 'http://localhost/api/v2',
            defaultRequestOptions: {
                errorCallback: (response) => {
                    throw response.problem ?? response;
                }
            },
            fetch: async () =>
                new Response(JSON.stringify({ status: 403, title: message }), {
                    headers: { 'Content-Type': 'application/problem+json' },
                    status: 403
                })
        });
        postJSON.mockImplementation(client.postJSON.bind(client));
        vi.stubGlobal('crypto', { randomUUID: () => 'expected-state' });
        const login = microsoftLogin();
        const completed = expect(login).resolves.toBeUndefined();
        popup.location = new URL('http://localhost:7131/?code=authorization-code&state=expected-state');
        await vi.advanceTimersByTimeAsync(500);
        await completed;
        expect(toastError).toHaveBeenCalledExactlyOnceWith(message);
        expect(accessToken.current).toBeNull();
        expect(goto).not.toHaveBeenCalled();
    });

    it.each(['state=wrong-state', '', 'error=access_denied'])('does not exchange the code when the callback contains %s', async (query) => {
        vi.stubGlobal('crypto', { randomUUID: () => 'expected-state' });
        const login = microsoftLogin();
        const rejected = expect(login).rejects.toThrow(query.includes('error=') ? 'access_denied' : 'Invalid state');

        popup.location = new URL(`http://localhost:7131/?code=authorization-code&${query}`);
        await vi.advanceTimersByTimeAsync(500);
        await rejected;

        expect(postJSON).not.toHaveBeenCalled();
        expect(accessToken.current).toBeNull();
        expect(goto).not.toHaveBeenCalled();
        expect(popup.close).toHaveBeenCalledOnce();
    });
});
