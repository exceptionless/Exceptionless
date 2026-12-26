import { ProblemDetails } from '@foundatiofx/fetchclient';
import { isHttpError } from '@sveltejs/kit';
import { toast } from 'svelte-sonner';

import { isUpgradeRequired } from '#features/billing/upgrade-required.svelte.ts';

/** True when only a refresh failed, so the loaded data can stay on screen. A 404 or an upgrade prompt still has to be handled. */
export function canKeepLoadedData(query: { error: unknown; isRefetchError: boolean }): boolean {
    return query.isRefetchError && !isHttpError(query.error, 404) && !isUpgradeRequired(query.error);
}

/** Tells the user why the API rejected a list query, such as an unsupported search filter. */
export function showInvalidQueryProblem(error: unknown): boolean {
    if (!(error instanceof ProblemDetails) || error.status !== 400) {
        return false;
    }

    toast.error(error.title || 'This search could not be run. Check the filter and try again.');
    return true;
}
