import { type FetchClient, type FetchClientProvider, getCurrentProvider, ProblemDetails } from '@foundatiofx/fetchclient';
import { SvelteDate } from 'svelte/reactivity';

import { accessToken } from '#features/auth/index.svelte.ts';

import { getApiUrl } from './urls';

export { DEFAULT_LIMIT, MAXIMUM_SKIP } from './constants';

/**
 * Represents the default timezone offset based on the user's local time.
 * If the user's timezone offset is not 0 (UTC), returns the offset in minutes with a 'm' suffix.
 * If the user's timezone offset is 0, returns undefined.
 */
export const DEFAULT_OFFSET = new SvelteDate().getTimezoneOffset() !== 0 ? new SvelteDate().getTimezoneOffset() * -1 + 'm' : undefined;

/**
 * The time zone date histograms bucket in. An IANA zone keeps day buckets on local midnight across daylight saving changes,
 * which a fixed offset can't: buckets from the other half of the year would start at 1 AM or 11 PM local time.
 */
export const DEFAULT_HISTOGRAM_TIME_ZONE = getHistogramTimeZone();

export class FetchClientStatus {
    public isLoading = $state(false);

    constructor(target?: FetchClient | FetchClientProvider) {
        if (!target) {
            target = getCurrentProvider();
        }

        target.loading.on((loading) => {
            this.isLoading = loading!;
        });
    }
}

export async function fetchApiJson<T>(path: string, init: RequestInit): Promise<T> {
    const headers = new Headers(init.headers);
    if (accessToken.current) {
        headers.set('Authorization', `Bearer ${accessToken.current}`);
    }

    const response = await fetch(getApiUrl(path), {
        ...init,
        headers
    });

    if (!response.ok) {
        throw await toProblemDetails(response);
    }

    return (await response.json()) as T;
}

/** The `date` aggregation term, bucketed in the user's time zone, e.g. `date^Europe/Amsterdam`. */
export function getDateHistogramTerm(field = 'date'): string {
    return DEFAULT_HISTOGRAM_TIME_ZONE ? `${field}^${DEFAULT_HISTOGRAM_TIME_ZONE}` : field;
}

export function useFetchClientStatus(target?: FetchClient | FetchClientProvider) {
    return new FetchClientStatus(target);
}

function getHistogramTimeZone(): string | undefined {
    try {
        const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone;
        // Unquoted aggregation terms can't contain whitespace or query syntax characters.
        if (timeZone && timeZone !== 'UTC' && /^[\w+\-/]+$/.test(timeZone)) {
            return timeZone;
        }
    } catch {
        // Fall back to the fixed offset below.
    }

    return DEFAULT_OFFSET;
}

async function toProblemDetails(response: Response): Promise<ProblemDetails> {
    const contentType = response.headers.get('Content-Type') ?? '';
    if (contentType.startsWith('application/problem+json') || contentType.startsWith('application/json')) {
        try {
            const problem = Object.assign(new ProblemDetails(), (await response.json()) as Partial<ProblemDetails>);
            problem.status ??= response.status;
            return problem;
        } catch {
            // Fall through to a generic error for non-problem JSON payloads.
        }
    }

    return new ProblemDetails().setErrorMessage(`Unexpected status code: ${response.status}`);
}
