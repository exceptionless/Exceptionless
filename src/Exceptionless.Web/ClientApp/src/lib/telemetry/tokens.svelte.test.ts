import { BrowserExceptionlessClient } from '@exceptionless/browser';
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

    it.each([`/reset-password/${token}?cancel=true`, `/status?redirect=${encodeURIComponent(`/reset-password/${token}?cancel=true`)}`])(
        'masks the token everywhere an event can hold it on %s',
        async (path) => {
            // Arrange
            window.history.replaceState(null, '', path);
            const cancelPath = `/api/v2/auth/cancel-reset-password/${token}`;
            // The line break before the token must not turn into an invalid JSON escape, which would discard the event.
            const error = Object.assign(new Error(`{"instance":"POST ${cancelPath}"}\n${token}`), { response: { url: `http://localhost${cancelPath}` } });
            error.stack = `at http://localhost/reset-password/${token}:3:4`;

            // Act
            await client.submitException(error);
            await client.submitNotFound(`POST ${cancelPath}`);

            // Assert
            const events = vi.mocked(client.config.services.queue.enqueue).mock.calls.map(([event]) => event);
            expect(events).toHaveLength(2);
            expect(JSON.stringify(events)).not.toContain(token);
            expect(events[0]?.data?.['@error']).toMatchObject({ message: '{"instance":"POST /api/v2/auth/cancel-reset-password/:token"}\n:token' });
            expect(events[1]?.source).toBe('POST /api/v2/auth/cancel-reset-password/:token');
        }
    );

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
