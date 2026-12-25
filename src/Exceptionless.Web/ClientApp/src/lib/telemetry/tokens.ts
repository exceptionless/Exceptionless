import type { Configuration } from '@exceptionless/browser';

// Reset, verification, and invitation tokens are 40 random letters and digits. A URL-encoded separator can add to the run.
// Hexadecimal runs are commit or content hashes; a random token is never all hexadecimal in practice.
const TOKEN_REGEX = /(?![0-9a-f]{40})[0-9a-z]{40,}/gi;

/** Keeps URL tokens out of reported events. Other event data is left alone. */
export function configureTokenMasking(config: Configuration): void {
    // Runs after the client adds the error (priority 30) and the page URL (priority 70).
    config.addPlugin('mask-url-tokens', 75, async ({ event }) => {
        if (event.source) {
            event.source = maskTokens(event.source);
        }

        for (const key of ['@error', '@request']) {
            if (event.data?.[key]) {
                event.data[key] = JSON.parse(JSON.stringify(event.data[key], (_, value) => (typeof value === 'string' ? maskTokens(value) : value)));
            }
        }
    });
}

export function hasToken(value: string): boolean {
    return maskTokens(value) !== value;
}

function maskTokens(value: string): string {
    return value.replace(TOKEN_REGEX, ':token');
}
