import { ProblemDetails } from '@foundatiofx/fetchclient';
import { toast } from 'svelte-sonner';

/** Tells the user why the API rejected a list query, such as an unsupported search filter. */
export function showInvalidQueryProblem(error: unknown): boolean {
    if (!(error instanceof ProblemDetails) || error.status !== 400) {
        return false;
    }

    toast.error(error.title || 'This search could not be run. Check the filter and try again.');
    return true;
}
