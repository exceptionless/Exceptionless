import { toast } from 'svelte-sonner';
import { SvelteDate } from 'svelte/reactivity';

import type { AllMatchingTarget } from '#features/shared/all-matching-selection.svelte.ts';

import { organization } from '#features/organizations/context.svelte.ts';
import { postBulkOperation } from '#features/tasks/api.svelte.ts';
import {
    BulkOperationSelectionKind,
    STACKS_CHANGE_STATUS_OPERATION,
    STACKS_DELETE_OPERATION,
    STACKS_MARK_CRITICAL_OPERATION,
    STACKS_MARK_FIXED_OPERATION,
    STACKS_SNOOZE_OPERATION
} from '#features/tasks/models.ts';
import { getProblemMessage } from '#shared/validation.ts';

export interface PendingConfirm {
    /** The verb of the confirmation's title and button, e.g. "Mark" in "Mark 2 Stacks Ignored". */
    action: string;
    /** What the choice does, shown in the confirmation, e.g. the snooze duration and when it ends. */
    detail?: string;
    /** The action only changes future occurrences (marking them critical), not the stack's existing events. */
    futureOccurrencesOnly?: boolean;
    /** What the stacks become, e.g. "Ignored" in "Mark 2 Stacks Ignored". */
    outcome?: string;
    parameters: Record<string, string>;
    type: string;
}

export type SnoozePeriod = '6hours' | 'day' | 'month' | 'week';

export interface StackBulkActionsOptions {
    /** When set, actions run against every stack with events matching the filter instead of the selected stacks. */
    allMatching: () => AllMatchingTarget | undefined;
    /** How many stacks "all matching" covers. Defaults to the target's own count, which for the events list counts events. */
    allMatchingStackCount?: () => number | undefined;
    /** Called once an action was started, so the selection can be cleared. */
    onStarted: (allMatching: boolean) => void;
    /**
     * Set on the events list, where the stacks come from the selected events: how many events are selected. A stack action
     * changes every event in the stack, not only the selected ones, so every action asks first and says so.
     */
    selectedEventCount?: () => number;
    /** The ids of the selected stacks. */
    stackIds: () => string[];
}

/**
 * The stack bulk actions, shared by the stacks list and the events list (where they act on the stacks of the selected
 * events). Every action runs as a background task: on the selected stacks by id, or on everything matching the filter.
 * Create it while a component initializes; the menu items and the dialogs are separate components that use it, because
 * the dialogs have to outlive the menu that opened them.
 */
export class StackBulkActions {
    public openConfirm = $state(false);
    public openDiscarded = $state(false);
    public openFixed = $state(false);
    public openRemove = $state(false);
    public pendingConfirm = $state<PendingConfirm>();

    /** Something is selected the actions can run on. The stack count of "all matching" can still be unknown. */
    public get canRun(): boolean {
        return this.matchingFilter || this.#options.stackIds().length > 0;
    }

    /** How many stacks an action changes. 0 when it runs against everything matching and the stack count isn't known yet. */
    public get count(): number {
        const target = this.#options.allMatching();
        if (target) {
            return this.#options.allMatchingStackCount ? (this.#options.allMatchingStackCount() ?? 0) : target.count;
        }

        return this.#options.stackIds().length;
    }

    /** True on the events list, where an action reaches events beyond the selection. */
    public get fromEvents(): boolean {
        return !!this.#options.selectedEventCount;
    }

    public get matchingFilter(): boolean {
        return !!this.#options.allMatching();
    }

    public get selectedEventCount(): number | undefined {
        return this.#options.selectedEventCount?.();
    }

    #confirmedIdentity = $state<string>();

    // Set before the first await so a second click can't start another operation.
    #isStarting = false;

    readonly #options: StackBulkActionsOptions;

    readonly #startBulk = postBulkOperation();

    get #selectionIdentity(): string {
        const target = this.#options.allMatching();
        return JSON.stringify(
            target
                ? ['filter', target.organizationId, target.filter ?? '', target.time ?? null, target.offset ?? null]
                : ['ids', ...this.#options.stackIds().toSorted()]
        );
    }

    constructor(options: StackBulkActionsOptions) {
        this.#options = options;

        // Navigation or a live update can change the selection while a confirmation is open. Close it instead of letting
        // the user confirm an action for something other than what they were shown.
        $effect(() => {
            if (this.#confirmedIdentity !== this.#selectionIdentity) {
                this.openRemove = false;
                this.openDiscarded = false;
                this.openFixed = false;
                this.openConfirm = false;
            }
        });
    }

    public async markCritical(critical: boolean): Promise<void> {
        await this.#runOrConfirm({
            action: 'Mark',
            detail: critical
                ? "Future occurrences are marked critical. Whether that sends notifications depends on each project's notification settings."
                : 'Future occurrences are no longer marked critical.',
            futureOccurrencesOnly: true,
            outcome: critical ? 'Critical' : 'Not Critical',
            parameters: {
                critical: critical ? 'true' : 'false'
            },
            type: STACKS_MARK_CRITICAL_OPERATION
        });
    }

    public async markDiscarded(): Promise<void> {
        await this.#start(STACKS_CHANGE_STATUS_OPERATION, {
            status: 'discarded'
        });
    }

    public async markFixed(version?: string): Promise<void> {
        await this.#start(
            STACKS_MARK_FIXED_OPERATION,
            version
                ? {
                      version
                  }
                : {}
        );
    }

    public async markIgnored(): Promise<void> {
        await this.#runOrConfirm({
            action: 'Mark',
            outcome: 'Ignored',
            parameters: {
                status: 'ignored'
            },
            type: STACKS_CHANGE_STATUS_OPERATION
        });
    }

    public async markOpen(): Promise<void> {
        await this.#runOrConfirm({
            action: 'Mark',
            outcome: 'Open',
            parameters: {
                status: 'open'
            },
            type: STACKS_CHANGE_STATUS_OPERATION
        });
    }

    public async markSnoozed(period: SnoozePeriod): Promise<void> {
        const snoozeUntilUtc = new SvelteDate();
        let duration: string;
        switch (period) {
            case '6hours':
                snoozeUntilUtc.setHours(snoozeUntilUtc.getHours() + 6);
                duration = '6 hours';
                break;
            case 'day':
                snoozeUntilUtc.setDate(snoozeUntilUtc.getDate() + 1);
                duration = '1 day';
                break;
            case 'week':
                snoozeUntilUtc.setDate(snoozeUntilUtc.getDate() + 7);
                duration = '1 week';
                break;
            case 'month':
            default:
                snoozeUntilUtc.setMonth(snoozeUntilUtc.getMonth() + 1);
                duration = '1 month';
                break;
        }

        await this.#runOrConfirm({
            action: 'Snooze',
            detail: `Snooze for ${duration}, until ${snoozeUntilUtc.toLocaleString()}.`,
            parameters: {
                snooze_until_utc: snoozeUntilUtc.toISOString()
            },
            type: STACKS_SNOOZE_OPERATION
        });
    }

    /** Opens the confirmation for an action that always asks first, whatever is selected. */
    public openDialog(dialog: 'discarded' | 'fixed' | 'remove'): void {
        this.#confirmedIdentity = this.#selectionIdentity;
        this.openDiscarded = dialog === 'discarded';
        this.openFixed = dialog === 'fixed';
        this.openRemove = dialog === 'remove';
    }

    public async remove(): Promise<void> {
        await this.#start(STACKS_DELETE_OPERATION, {});
    }

    public async runPending(): Promise<void> {
        const request = this.pendingConfirm;
        if (request) {
            await this.#start(request.type, request.parameters);
        }
    }

    /**
     * Selected stacks run right away. Everything matching a filter asks first, since the user can't see every stack it covers,
     * and so does every action on the events list, since it changes events that weren't selected.
     */
    async #runOrConfirm(request: PendingConfirm): Promise<void> {
        this.#confirmedIdentity = this.#selectionIdentity;
        if (this.#options.allMatching() || this.fromEvents) {
            this.pendingConfirm = request;
            this.openConfirm = true;
            return;
        }

        await this.#start(request.type, request.parameters);
    }

    /**
     * Runs the action as a background task, on the selected stacks or on everything matching the filter. Ids go in the request
     * body, so any number of selected stacks works. When it can't be started the problem is shown and the selection is kept.
     */
    async #start(type: string, parameters: Record<string, string>): Promise<void> {
        const target = this.#options.allMatching();
        const stackIds = this.#options.stackIds();
        const organizationId = target?.organizationId ?? organization.current;
        if (!organizationId || !this.canRun || this.#isStarting || this.#confirmedIdentity !== this.#selectionIdentity) {
            return;
        }

        this.#isStarting = true;
        try {
            try {
                await this.#startBulk.mutateAsync({
                    organization_id: organizationId,
                    parameters: Object.keys(parameters).length > 0 ? parameters : undefined,
                    selection: target
                        ? {
                              filter: target.filter ?? '',
                              kind: BulkOperationSelectionKind.Filter,
                              offset: target.offset,
                              time: target.time
                          }
                        : {
                              ids: stackIds,
                              kind: BulkOperationSelectionKind.Ids
                          },
                    type
                });
            } catch (error) {
                // Keep the selection so the user can try again, for example after another delete finishes.
                toast.error(getProblemMessage(error, 'Unable to start the operation on the selected stacks.'));
                return;
            }

            // The task panel at the bottom of the page shows the operation and its progress.
            this.#options.onStarted(!!target);
        } finally {
            this.#isStarting = false;
        }
    }
}
