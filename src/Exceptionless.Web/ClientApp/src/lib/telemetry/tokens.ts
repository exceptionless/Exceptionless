import type { Configuration, ErrorInfo, RequestInfo } from '@exceptionless/browser';

// The routes that carry an emailed token in the path, and the token query parameter of the sign up and verify links.
// The separators are URL-encoded when the link is the redirect of another page.
const URL_TOKEN_REGEX = /((?:\/|%2F)(?:reset-password|cancel-reset-password|verify-email-address)(?:\/|%2F)|(?:[?&]|%3F|%26)token(?:=|%3D))[0-9a-z]+/gi;

/** Keeps password reset, verification and invitation tokens out of the URLs in reported events. */
export function configureTokenMasking(config: Configuration): void {
    // Leaves values named token, such as the query parameter and the route parameter, out of events.
    config.addDataExclusions('token');

    // Runs after the client adds the error (priority 30) and the page URL (priority 70).
    config.addPlugin('mask-url-tokens', 75, async ({ event }) => {
        event.source = maskUrlTokens(event.source);

        const request = event.data?.['@request'] as RequestInfo | undefined;
        if (request) {
            request.path = maskUrlTokens(request.path);

            // Pages that send people back afterwards keep the original link here.
            if (request.query_string?.redirect) {
                request.query_string.redirect = maskUrlTokens(request.query_string.redirect);
            }
        }

        const error = event.data?.['@error'] as ErrorInfo | undefined;
        if (error) {
            // An unhandled API problem is reported as JSON, which includes the request path.
            error.message = maskUrlTokens(error.message);

            // Scripts inside the page are reported with the page URL as their file name.
            for (const frame of error.stack_trace ?? []) {
                frame.file_name = maskUrlTokens(frame.file_name);
            }
        }
    });
}

function maskUrlTokens<T extends string | undefined>(value: T): T {
    return value?.replace(URL_TOKEN_REGEX, '$1:token') as T;
}
