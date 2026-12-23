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
export function createAllMatchingSelection(getIdentity: () => string, refreshCount: () => Promise<number | undefined>) {
    let selection = $state<AllMatchingSelection>();

    async function updateCount(selected: AllMatchingSelection) {
        let count: number | undefined;
        try {
            count = await refreshCount();
        } catch {
            // A failed count refresh leaves the displayed estimate in place.
            return;
        }

        if (count !== undefined && selection === selected && selected.identity === getIdentity()) {
            selected.count = count;
        }
    }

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
        /**
         * Keeps the selection when the query changed only in form, such as rearranged filter chips that still match the
         * same items. Pass the identity captured before the change.
         */
        keep(previousIdentity: string) {
            if (selection && selection.identity === previousIdentity) {
                selection.identity = getIdentity();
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
            void updateCount(selection);
            return true;
        }
    };
}

/** The identity of the query a list is showing. Events and stacks lists both use it. */
export function getAllMatchingIdentity(parts: { filter?: null | string; organizationId?: string; savedViewId?: string; time?: null | string }): string {
    return JSON.stringify([parts.organizationId ?? null, parts.filter ?? null, parts.time ?? null, parts.savedViewId ?? null]);
}
