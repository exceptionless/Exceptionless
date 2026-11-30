export interface AllMatchingSelection {
    /** How many items matched when the user chose "select all matching". */
    count: number;
    /** The query the selection was made for. */
    identity: string;
}

/** Everything matching the current filter, as passed to an action menu. The count is an estimate. */
export interface AllMatchingTarget {
    count: number;
    filter?: string;
    offset?: string;
    organizationId: string;
    time?: string;
}

/**
 * Tracks the Gmail-style "everything matching this filter" selection. The selection belongs to the query it was made
 * for: as soon as the query identity (organization, filter, time range, saved view) changes it is no longer active, so
 * an action can never run against a different set of events than the user confirmed.
 */
export function createAllMatchingSelection(getIdentity: () => string) {
    let selection = $state<AllMatchingSelection>();

    return {
        get active(): AllMatchingSelection | undefined {
            return selection && selection.identity === getIdentity() ? selection : undefined;
        },
        clear() {
            selection = undefined;
        },
        /** The query the list is showing right now. Capture it before awaiting a count, then pass it to select. */
        get identity(): string {
            return getIdentity();
        },
        /** Updates the estimate only while the same selection and query are still active. */
        async refreshCount(refresh: () => Promise<number | undefined>): Promise<void> {
            const selected = selection;
            if (!selected || selected.identity !== getIdentity()) {
                return;
            }

            const count = await refresh();
            if (count !== undefined && selected === selection && selected.identity === getIdentity()) {
                selected.count = count;
            }
        },
        /**
         * Selects everything matching the current query. When an expected identity is given and the query changed in
         * the meantime (the count was fetched for a different filter), nothing is selected and false is returned.
         */
        select(count: number, expectedIdentity?: string): boolean {
            const identity = getIdentity();
            if (expectedIdentity !== undefined && expectedIdentity !== identity) {
                return false;
            }

            selection = {
                count,
                identity
            };
            return true;
        }
    };
}

/** The identity of the query a list is showing. Events and stacks lists both use it. */
export function getAllMatchingIdentity(parts: { filter?: null | string; organizationId?: string; savedViewId?: string; time?: null | string }): string {
    return JSON.stringify([parts.organizationId ?? null, parts.filter ?? null, parts.time ?? null, parts.savedViewId ?? null]);
}
