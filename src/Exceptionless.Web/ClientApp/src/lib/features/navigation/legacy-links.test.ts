import { describe, expect, it } from 'vitest';

import { canonicalAppUrl, isSignInCallback } from './legacy-links';

const origin = 'https://localhost:7131';

describe('primary legacy links', () => {
    it.each([
        ['/#!/event/by-ref/order.123?project=abc', '/event/by-ref/order.123?project=abc'],
        ['/#/signup?token=a%2Bb%2Fc%3D', '/signup?token=a%2Bb%2Fc%3D'],
        ['/#!/account/verify?token=verify-token', '/account/verify?token=verify-token'],
        ['/account/manage?projectId=abc&tab=notifications', '/account/notifications?project=abc'],
        ['/organization/abc/manage?tab=billing', '/organization/abc/billing'],
        ['/#!/organization/abc/upgrade', '/organization/abc/upgrade'],
        ['/organization/abc/frequent', '/organization/abc/dashboard?view=stacks'],
        ['/project/abc/error/timeline', '/project/abc/dashboard?type=error'],
        ['/project/abc/error/frequent?time=all', '/project/abc/dashboard?time=all&type=error&view=stacks'],
        ['/project/abc/error/new', '/project/abc/dashboard?type=error&view=stacks'],
        ['/project/abc/manage?tab=integrations&code=slack-code', '/project/abc/integrations?code=slack-code'],
        ['/#!/stack/abc/mark-fixed', '/stack/abc/mark-fixed'],
        ['/#/stack/abc/ignored', '/stack/abc/ignored'],
        ['/stack/abc/stop-notifications', '/stack/abc/ignored'],
        ['/#!/dashboard', '/event'],
        ['/#!/frequent', '/stack'],
        ['/#!/type/error/dashboard', '/event?type=error'],
        ['/#!/type/error/frequent', '/stack?type=error'],
        ['/#!/type/404/new', '/stack?type=404'],
        ['/#!/type/log/events', '/event?type=log'],
        ['/#!/type/usage/users', '/stack?type=usage'],
        ['/#!/recent', '/stack'],
        ['/project/abc/frequent', '/project/abc/dashboard?view=stacks'],
        ['/project/abc/404/users', '/project/abc/dashboard?type=404&view=stacks'],
        ['/project/abc/log/events', '/project/abc/dashboard?type=log'],
        ['/organization/abc/error/new', '/organization/abc/dashboard?type=error&view=stacks'],
        ['/organization/abc/timeline', '/organization/abc/dashboard'],
        ['/organization/abc/users', '/organization/abc/users'],
        ['/organization/abc/error/users', '/organization/abc/dashboard?type=error&view=stacks'],
        ['/#!/session/events', '/sessions'],
        ['/project/abc/session/events', '/project/abc/dashboard?view=sessions'],
        ['/project/abc/session/frequent', '/project/abc/dashboard?view=sessions'],
        ['/organization/abc/session/dashboard', '/organization/abc/dashboard?view=sessions'],
        ['/#!/type/session/frequent', '/sessions'],
        ['/#!/type/session/events', '/sessions'],
        ['/type/a%2Fb/new', '/stack?type=a%2Fb'],
        ['/organization/abc/session/events', '/organization/abc/dashboard?view=sessions'],
        ['/#!/status/regressed', '/stack?status=regressed'],
        ['/project/abc/status/fixed', '/project/abc/dashboard?status=fixed&view=stacks'],
        ['/organization/abc/status/snoozed', '/organization/abc/dashboard?status=snoozed&view=stacks'],
        ['/status', '/status'],
        ['/system/oauth-applications/new', '/system/oauth-applications/new'],
        ['/project/new', '/project/new'],
        ['/unknown/old/page', '/unknown/old/page'],
        ['/event/abc#data', '/event/abc#data']
    ])('maps %s to %s without a second redirect', (input, expected) => {
        const result = canonicalAppUrl(new URL(input, origin));
        expect(result.href).toBe(origin + expected);
        expect(canonicalAppUrl(result).href).toBe(result.href);
    });

    it('retains outer query parameters in hash-router links', () => {
        const result = canonicalAppUrl(new URL('/?source=email#!/signup?token=invite', origin));
        expect(result.searchParams.get('source')).toBe('email');
        expect(result.searchParams.get('token')).toBe('invite');
    });

    it.each(['/#//evil.example/login', '/#!//evil.example/login'])('never follows a protocol-relative hash: %s', (input) => {
        expect(canonicalAppUrl(new URL(input, origin)).origin).toBe(origin);
    });
});

describe('social sign-in callback', () => {
    it.each(['/?code=secret&state=state', '/?error=access_denied', '/#access_token=secret&state=state'])('leaves the response at the origin: %s', (input) => {
        const url = new URL(input, origin);
        expect(isSignInCallback(url)).toBe(true);
        expect(canonicalAppUrl(url).href).toBe(url.href);
    });

    it.each(['/project/abc/integrations?code=slack', '/signup?token=invite', '/#!/event/abc'])('does not intercept %s', (input) => {
        expect(isSignInCallback(new URL(input, origin))).toBe(false);
    });
});
