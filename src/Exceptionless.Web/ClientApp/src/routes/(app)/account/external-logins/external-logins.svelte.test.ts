import { fireEvent, render, screen } from '@testing-library/svelte';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { OAuthAccount } from '#generated/api.ts';

const { githubLogin, googleLogin, microsoftLogin, refetch, state, toast, unlinkOAuthAccount } = vi.hoisted(() => ({
    githubLogin: vi.fn(),
    googleLogin: vi.fn(),
    microsoftLogin: vi.fn(),
    refetch: vi.fn(),
    state: {
        enableOAuthLogin: false,
        hasLocalAccount: true,
        isLoaded: true,
        oauthAccounts: [{ provider: 'facebook', provider_user_id: 'legacy-facebook-id', username: 'legacy-user' }] as Partial<OAuthAccount>[],
        providers: ['GitHub', 'Google', 'Microsoft']
    },
    toast: { dismiss: vi.fn(), error: vi.fn(), success: vi.fn() },
    unlinkOAuthAccount: vi.fn()
}));

import ExternalLogins from './+page.svelte';

vi.mock('#features/auth/index.svelte.ts', () => ({
    get enableOAuthLogin() {
        return state.enableOAuthLogin;
    },
    get gitHubClientId() {
        return state.enableOAuthLogin && state.providers.includes('GitHub') ? 'github-client-id' : '';
    },
    githubLogin,
    get googleClientId() {
        return state.enableOAuthLogin && state.providers.includes('Google') ? 'google-client-id' : '';
    },
    googleLogin,
    get microsoftClientId() {
        return state.enableOAuthLogin && state.providers.includes('Microsoft') ? 'microsoft-client-id' : '';
    },
    microsoftLogin
}));
vi.mock('#features/auth/api.svelte.ts', () => ({ unlinkOAuthAccount }));
vi.mock('svelte-sonner', () => ({ toast }));
vi.mock('#features/users/api.svelte.ts', () => ({
    getMeQuery: () => ({
        data: state.isLoaded
            ? {
                  has_local_account: state.hasLocalAccount,
                  o_auth_accounts: state.oauthAccounts
              }
            : undefined,
        refetch
    })
}));

describe('external logins', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        state.enableOAuthLogin = false;
        state.hasLocalAccount = true;
        state.isLoaded = true;
        state.providers = ['GitHub', 'Google', 'Microsoft'];
        state.oauthAccounts = [{ provider: 'facebook', provider_user_id: 'legacy-facebook-id', username: 'legacy-user' }];
    });

    it('hides external logins when no providers are configured', () => {
        render(ExternalLogins);

        expect(screen.getByText('External login providers are not configured.')).toBeVisible();
        expect(screen.queryByRole('button', { name: /Link .* account/ })).not.toBeInTheDocument();
        expect(screen.queryByText('Existing external logins')).not.toBeInTheDocument();
        expect(screen.queryByText('facebook (legacy-user)')).not.toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'Remove facebook account' })).not.toBeInTheDocument();
    });

    it.each(['facebook', 'WindowsLive'])('protects the last active login when a retained %s account exists', (retiredProvider) => {
        state.enableOAuthLogin = true;
        state.hasLocalAccount = false;
        state.oauthAccounts = [
            { provider: 'google', provider_user_id: 'google-user', username: 'user@example.com' },
            { provider: retiredProvider, provider_user_id: 'retired-user', username: 'user@example.com' }
        ];

        render(ExternalLogins);

        expect(screen.getByRole('button', { name: 'Remove google account' })).toBeDisabled();
        expect(screen.getByRole('button', { name: `Remove ${retiredProvider} account` })).toBeEnabled();
    });

    it.each([true, false])('allows unlinking when another login remains, with local account: %s', (hasLocalAccount) => {
        state.enableOAuthLogin = true;
        state.hasLocalAccount = hasLocalAccount;
        state.oauthAccounts = [{ provider: 'google', provider_user_id: 'google-user', username: 'user@example.com' }];
        if (!hasLocalAccount) {
            state.oauthAccounts.push({ provider: 'microsoft', provider_user_id: 'microsoft-user', username: 'user@example.com' });
        }

        render(ExternalLogins);

        expect(screen.getByRole('button', { name: 'Remove google account' })).toBeEnabled();
    });

    it('shows refreshed provider details and keeps the legacy label for other and duplicate links', () => {
        // Arrange
        state.enableOAuthLogin = true;
        state.oauthAccounts = [
            {
                extra_data: { display_email: 'new@example.test', display_name: 'Provider Name' },
                provider: 'google',
                provider_user_id: 'shared-id',
                username: 'original@example.test'
            },
            // Older accounts can have the same link stored twice.
            { provider: 'google', provider_user_id: 'shared-id', username: 'original@example.test' },
            { provider: 'github', provider_user_id: 'shared-id', username: 'legacy-user' }
        ];

        // Act
        render(ExternalLogins);

        // Assert
        expect(screen.getByText('Google (Provider Name · new@example.test)')).toBeVisible();
        expect(screen.getByText('Google (original@example.test)')).toBeVisible();
        expect(screen.getByText('GitHub (legacy-user)')).toBeVisible();
    });

    it.each([
        ['GitHub', githubLogin],
        ['Google', googleLogin],
        ['Microsoft', microsoftLogin]
    ])('links %s to the signed-in user', async (provider, login) => {
        // Arrange
        state.enableOAuthLogin = true;
        render(ExternalLogins);

        // Act
        await fireEvent.click(screen.getByRole('button', { name: `Link ${provider} account` }));

        // Assert
        expect(login).toHaveBeenCalledExactlyOnceWith({ linkToCurrentUser: true });
    });

    it.each(['GitHub', 'Google', 'Microsoft'])('only offers %s when it is the only configured provider', (provider) => {
        // Arrange
        state.enableOAuthLogin = true;
        state.providers = [provider];

        // Act
        render(ExternalLogins);

        // Assert
        const linkButtons = screen.getAllByRole('button', { name: /^Link .* account$/ });
        expect(linkButtons).toHaveLength(1);
        expect(linkButtons[0]).toHaveAccessibleName(`Link ${provider} account`);
    });

    it.each([true, false])('shows an empty list without linked accounts, with a loaded user: %s', (isLoaded) => {
        // Arrange
        state.enableOAuthLogin = true;
        state.isLoaded = isLoaded;
        state.oauthAccounts = [];

        // Act
        render(ExternalLogins);

        // Assert
        expect(screen.getByText('No external logins were found.')).toBeVisible();
    });

    it('labels accounts without a username or a known provider', () => {
        // Arrange
        state.enableOAuthLogin = true;
        state.oauthAccounts = [
            { provider: 'github', provider_user_id: 'github-user', username: '' },
            { provider: 'custom', provider_user_id: 'custom-user', username: 'custom-name' }
        ];

        // Act
        render(ExternalLogins);

        // Assert
        expect(screen.getByText('GitHub (github-user)')).toBeVisible();
        expect(screen.getByText('custom (custom-name)')).toBeVisible();
    });

    it('refreshes the list after unlinking an account', async () => {
        // Arrange
        state.enableOAuthLogin = true;
        unlinkOAuthAccount.mockResolvedValue({ ok: true });
        render(ExternalLogins);

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Remove facebook account' }));

        // Assert
        await vi.waitFor(() => expect(toast.success).toHaveBeenCalledExactlyOnceWith('Successfully unlinked facebook account.'));
        expect(unlinkOAuthAccount).toHaveBeenCalledExactlyOnceWith('facebook', 'legacy-facebook-id');
        expect(refetch).toHaveBeenCalledOnce();
        expect(toast.error).not.toHaveBeenCalled();
    });

    it.each([
        ['is rejected', () => Promise.resolve({ ok: false })],
        ['cannot be sent', () => Promise.reject(new Error('Network unavailable'))]
    ])('shows an error when the unlink request %s', async (_, respond) => {
        // Arrange
        state.enableOAuthLogin = true;
        unlinkOAuthAccount.mockImplementation(respond);
        render(ExternalLogins);

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Remove facebook account' }));

        // Assert
        await vi.waitFor(() => expect(toast.error).toHaveBeenCalledExactlyOnceWith('Error unlinking account. Please try again.'));
        expect(refetch).not.toHaveBeenCalled();
        expect(toast.success).not.toHaveBeenCalled();
    });
});
