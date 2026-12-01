<script module lang="ts">
    type TData = RowData;
</script>

<script generics="TData extends RowData" lang="ts">
    import ChevronDown from '@lucide/svelte/icons/chevron-down';
    import { type RowData, type StockFeatures, type Table } from '@tanstack/svelte-table';
    import { toast } from 'svelte-sonner';

    import type { AllMatchingTarget } from '#features/shared/all-matching-selection.svelte.ts';

    import { Button } from '#comp/ui/button/index.ts';
    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';
    import { organization } from '#features/organizations/context.svelte.ts';
    import StackBulkActionDialogs from '#features/stacks/components/stack-bulk-action-dialogs.svelte';
    import StackBulkActionItems from '#features/stacks/components/stack-bulk-action-items.svelte';
    import { StackBulkActions } from '#features/stacks/components/stack-bulk-actions.svelte.ts';
    import { postBulkOperation } from '#features/tasks/api.svelte.ts';
    import { BulkOperationSelectionKind, EVENTS_DELETE_OPERATION } from '#features/tasks/models.ts';
    import { getProblemMessage } from '#shared/validation.ts';

    import RemoveEventDialog from '../dialogs/remove-event-dialog.svelte';

    interface Props {
        /** When set, actions run against the filter instead of the selected rows. */
        allMatching?: AllMatchingTarget;
        /** How many stacks have events matching the filter, shown when a stack action runs against everything matching. */
        allMatchingStackCount?: number;
        /** Called once an all-matching action was started, so the selection can be cleared. */
        onAllMatchingStarted?: () => void;
        table: Table<StockFeatures, TData>;
    }

    let { allMatching, allMatchingStackCount, onAllMatchingStarted, table }: Props = $props();
    const componentId = $props.id();
    const bulkActionsDescriptionId = `${componentId}-bulk-actions-description`;
    const ids = $derived(table.getSelectedRowModel().flatRows.map((row) => row.id));
    const selectedCount = $derived(allMatching ? allMatching.count : ids.length);
    const selectionIdentity = $derived(
        JSON.stringify(
            allMatching
                ? ['filter', allMatching.organizationId, allMatching.filter ?? '', allMatching.time ?? null, allMatching.offset ?? null]
                : ['ids', ...ids.toSorted()]
        )
    );

    // Stack actions run on the distinct stacks of the selected events, or on every stack with events matching the filter.
    const stackActions = new StackBulkActions({
        allMatching: () => allMatching,
        allMatchingStackCount: () => allMatchingStackCount,
        onStarted: (isAllMatching) => {
            table.resetRowSelection();
            if (isAllMatching) {
                onAllMatchingStarted?.();
            }
        },
        selectedEventCount: () => ids.length,
        stackIds: () => [
            ...new Set(
                table
                    .getSelectedRowModel()
                    .flatRows.map((row) => (row.original as undefined | { stack_id?: string })?.stack_id)
                    .filter((stackId): stackId is string => !!stackId)
            )
        ]
    });

    let open = $state(false);
    let openRemoveEventDialog = $state<boolean>(false);
    let confirmedSelectionIdentity = $state<string>();
    // Set before the first await so a second click on the confirmation can't start another delete.
    let isRemoving = false;

    // Navigation or a live update can change the selection while the confirmation is open. Close it instead of letting
    // the user confirm a delete for something other than what they were shown.
    $effect(() => {
        if (openRemoveEventDialog && confirmedSelectionIdentity !== selectionIdentity) {
            openRemoveEventDialog = false;
        }
    });

    const startBulk = postBulkOperation();

    function confirmRemove(): void {
        confirmedSelectionIdentity = selectionIdentity;
        openRemoveEventDialog = true;
    }

    /**
     * Deletes the selected events, or everything matching the filter, as a background task. Ids go in the request body, so
     * any number of selected events works. When it can't be started the problem is shown and the selection is kept.
     */
    async function remove() {
        const target = allMatching;
        const selectedIds = ids;
        const organizationId = target?.organizationId ?? organization.current;
        if (!organizationId || selectedCount === 0 || isRemoving || confirmedSelectionIdentity !== selectionIdentity) {
            return;
        }

        isRemoving = true;
        try {
            try {
                await startBulk.mutateAsync({
                    organization_id: organizationId,
                    selection: target
                        ? {
                              filter: target.filter ?? '',
                              kind: BulkOperationSelectionKind.Filter,
                              offset: target.offset,
                              time: target.time
                          }
                        : {
                              ids: selectedIds,
                              kind: BulkOperationSelectionKind.Ids
                          },
                    type: EVENTS_DELETE_OPERATION
                });
            } catch (error) {
                // Keep the selection so the user can try again, for example after another delete finishes.
                toast.error(getProblemMessage(error, 'Unable to start deleting the selected events.'));
                return;
            }

            // The task panel at the bottom of the page shows the operation and its progress.
            table.resetRowSelection();
            if (target) {
                onAllMatchingStarted?.();
            }
        } finally {
            isRemoving = false;
        }
    }

    function setOpen(isOpen: boolean): void {
        open = selectedCount > 0 && isOpen;
    }
</script>

<DropdownMenu.Root bind:open={() => open, setOpen}>
    <DropdownMenu.Trigger>
        {#snippet child({ props })}
            <Button
                {...props}
                aria-describedby={selectedCount === 0 ? bulkActionsDescriptionId : undefined}
                aria-disabled={selectedCount === 0}
                class="rounded-l-lg rounded-r-none border-0 border-r aria-disabled:cursor-not-allowed aria-disabled:opacity-50"
                title={selectedCount === 0 ? 'Select one or more events to use bulk actions' : 'Actions'}
                variant="outline"
            >
                Actions
                <ChevronDown data-icon="inline-end" />
            </Button>
        {/snippet}
    </DropdownMenu.Trigger>
    <DropdownMenu.Content>
        {#if stackActions.count > 0}
            <DropdownMenu.Group>
                <DropdownMenu.GroupHeading>{stackActions.matchingFilter ? 'Stacks of matching events' : 'Stacks of selected events'}</DropdownMenu.GroupHeading>
                <p class="text-muted-foreground max-w-60 px-2 pb-1.5 text-xs" data-slot="stack-actions-scope">
                    Changes every event in these stacks, not only the {stackActions.matchingFilter ? 'matching' : 'selected'} events.
                </p>
                <StackBulkActionItems actions={stackActions} />
            </DropdownMenu.Group>
            <DropdownMenu.Separator />
        {/if}
        <DropdownMenu.Group>
            <DropdownMenu.GroupHeading>Events</DropdownMenu.GroupHeading>
            <DropdownMenu.Item onclick={confirmRemove} class="text-destructive" title="Delete event">Delete</DropdownMenu.Item>
        </DropdownMenu.Group>
    </DropdownMenu.Content>
</DropdownMenu.Root>
{#if selectedCount === 0}
    <span class="sr-only" id={bulkActionsDescriptionId}>Select one or more events to use bulk actions.</span>
{/if}

{#if openRemoveEventDialog}
    <RemoveEventDialog bind:open={openRemoveEventDialog} {remove} count={selectedCount} matchingFilter={!!allMatching} />
{/if}

<StackBulkActionDialogs actions={stackActions} />
