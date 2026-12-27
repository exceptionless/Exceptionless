import { BrowserExceptionlessClient, toError } from '@exceptionless/browser';
import { ProblemDetails } from '@foundatiofx/fetchclient';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { configureTokenMasking } from './tokens';

const token = 'aB3'.repeat(13) + 'z';
const version = '9.0.0+14d3af3032603bbc2b798e7d7887e7976e8b87f6';

describe('configureTokenMasking', () => {
    let client: BrowserExceptionlessClient;

    beforeEach(async () => {
        client = new BrowserExceptionlessClient();
        // Run the real client plugins without starting timers or sending events.
        vi.spyOn(client.config.services.queue, 'enqueue').mockResolvedValue(undefined);
        await client.startup((config) => {
            config.apiKey = 'local-test-key';
            config.updateSettingsWhenIdleInterval = 0;
            config.version = version;
            configureTokenMasking(config);
        });
    });

    afterEach(async () => {
        await client.suspend();
        window.history.replaceState(null, '', '/');
        vi.restoreAllMocks();
    });

    it.each([
        { expected: { path: '/reset-password/:token', query_string: { cancel: 'true' } }, path: `/reset-password/${token}?cancel=true` },
        { expected: { path: '/signup', query_string: {} }, path: `/signup?token=${token}` },
        {
            expected: { path: '/status', query_string: { redirect: '/reset-password/:token?cancel=true' } },
            path: `/status?redirect=${encodeURIComponent(`/reset-password/${token}?cancel=true`)}`
        },
        {
            expected: { path: '/login', query_string: { redirect: '/account/verify?token=:token' } },
            path: `/login?redirect=${encodeURIComponent(`/account/verify?token=${token}`)}`
        }
    ])('masks the token in the page URL $expected.path', async ({ expected, path }) => {
        // Arrange
        window.history.replaceState(null, '', path);

        // Act
        await client.submitLog('Example');

        // Assert
        const [event] = vi.mocked(client.config.services.queue.enqueue).mock.calls[0]!;
        expect(event.data?.['@request']).toMatchObject(expected);
        expect(JSON.stringify(event)).not.toContain(token);
    });

    it('masks the token in a reported API problem', async () => {
        // Arrange
        const problem = Object.assign(new ProblemDetails(), { instance: `POST /api/v2/auth/cancel-reset-password/${token}`, status: 500 });

        // Act
        await client.submitException(toError(problem));

        // Assert
        const [event] = vi.mocked(client.config.services.queue.enqueue).mock.calls[0]!;
        expect(event.data?.['@error']).toMatchObject({ message: '{"status":500,"instance":"POST /api/v2/auth/cancel-reset-password/:token","errors":{}}' });
    });

    it('masks the token in stack frames of scripts inside the page', async () => {
        // Arrange
        const error = new Error('Example');
        error.stack = `at http://localhost/reset-password/${token}:3:4`;

        // Act
        await client.submitException(error);

        // Assert
        const [event] = vi.mocked(client.config.services.queue.enqueue).mock.calls[0]!;
        expect(event.data?.['@error']).toMatchObject({ stack_trace: [{ file_name: 'http://localhost/reset-password/:token', line_number: 3 }] });
    });

    it('masks the token in the source of a request that was not found', async () => {
        // Arrange
        const source = `GET /api/v2/users/verify-email-address/${token}`;

        // Act
        await client.submitNotFound(source);

        // Assert
        const [event] = vi.mocked(client.config.services.queue.enqueue).mock.calls[0]!;
        expect(event.source).toBe('GET /api/v2/users/verify-email-address/:token');
    });

    it('leaves the token route parameter out of a page view', async () => {
        // Arrange
        const pageView = client.createFeatureUsage('reset-password/:token').setProperty('params', { token });

        // Act
        await pageView.submit();

        // Assert
        const [event] = vi.mocked(client.config.services.queue.enqueue).mock.calls[0]!;
        expect(JSON.stringify(event)).not.toContain(token);
    });

    it('reports URLs without a token, commit hashes, and the version unchanged', async () => {
        // Arrange
        window.history.replaceState(null, '', `/event/6512bd43d9caa6e02c990b0a?filter=${encodeURIComponent(`version:${version}`)}`);
        const error = new Error(`Request to /api/v2/events/6512bd43d9caa6e02c990b0a failed for ${version}`);
        error.stack = 'at http://localhost/_app/immutable/chunks/a1B2c3D4.js:3:4';

        // Act
        await client.submitException(error);

        // Assert
        const [event] = vi.mocked(client.config.services.queue.enqueue).mock.calls[0]!;
        expect(event.data).toMatchObject({
            '@error': { message: error.message, stack_trace: [{ file_name: 'http://localhost/_app/immutable/chunks/a1B2c3D4.js' }] },
            '@request': { path: '/event/6512bd43d9caa6e02c990b0a', query_string: { filter: `version:${version}` } },
            '@version': version
        });
    });
});
