<script module lang="ts">
    type TData = RowData;
</script>

<script generics="TData extends RowData" lang="ts">
    import ChevronDown from '@lucide/svelte/icons/chevron-down';
    import Merge from '@lucide/svelte/icons/merge';
    import { type RowData, type StockFeatures, type Table } from '@tanstack/svelte-table';

    import type { AllMatchingTarget } from '#features/shared/all-matching-selection.svelte.ts';

    import { Button } from '#comp/ui/button/index.ts';
    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';

    import type { RelatedStack } from '../models';

    import MergeStacksDialog from './dialogs/merge-stacks-dialog.svelte';
    import StackBulkActionDialogs from './stack-bulk-action-dialogs.svelte';
    import StackBulkActionItems from './stack-bulk-action-items.svelte';
    import { StackBulkActions } from './stack-bulk-actions.svelte.ts';

    interface Props {
        /** When set, actions run against the filter instead of the selected rows. */
        allMatching?: AllMatchingTarget;
        /** The stack of a row. Merge is offered when it's set. */
        getStack?: (row: TData) => (RelatedStack & { project_id: string }) | undefined;
        /** Called once an all-matching action was started, so the selection can be cleared. */
        onAllMatchingStarted?: () => void;
        table: Table<StockFeatures, TData>;
    }

    /** One stack to keep, and as many as the API merges into it at a time. */
    const MAXIMUM_MERGED_STACKS = 51;

    let { allMatching, getStack, onAllMatchingStarted, table }: Props = $props();
    const componentId = $props.id();
    const bulkActionsDescriptionId = `${componentId}-bulk-actions-description`;

    const actions = new StackBulkActions({
        allMatching: () => allMatching,
        onStarted: (isAllMatching) => {
            table.resetRowSelection();
            if (isAllMatching) {
                onAllMatchingStarted?.();
            }
        },
        stackIds: () => table.getSelectedRowModel().flatRows.map((row) => row.id)
    });

    let open = $state(false);
    let isMergeOpen = $state(false);
    let stacksToMerge = $state.raw<RelatedStack[]>([]);

    const selectedStacks = $derived(
        allMatching || !getStack
            ? []
            : table
                  .getSelectedRowModel()
                  .flatRows.map((row) => getStack(row.original))
                  .filter((stack) => !!stack)
    );
    const mergeProblem = $derived.by(() => {
        if (allMatching) {
            return 'Select the stacks to merge';
        }

        if (selectedStacks.length < 2) {
            return 'Select two or more stacks';
        }

        if (selectedStacks.length > MAXIMUM_MERGED_STACKS) {
            return `Select at most ${MAXIMUM_MERGED_STACKS} stacks`;
        }

        if (new Set(selectedStacks.map((stack) => stack.project_id)).size > 1) {
            return 'Select stacks of one project';
        }

        return new Set(selectedStacks.map((stack) => stack.type)).size > 1 ? 'Select stacks of one type' : undefined;
    });

    function openMerge(): void {
        // A live update can change the selection while the dialog is open. Merge what the user was shown.
        stacksToMerge = selectedStacks;
        isMergeOpen = true;
    }

    function setOpen(isOpen: boolean): void {
        open = actions.count > 0 && isOpen;
    }
</script>

<DropdownMenu.Root bind:open={() => open, setOpen}>
    <DropdownMenu.Trigger>
        {#snippet child({ props })}
            <Button
                {...props}
                aria-describedby={actions.count === 0 ? bulkActionsDescriptionId : undefined}
                aria-disabled={actions.count === 0}
                class="rounded-l-lg rounded-r-none border-0 border-r aria-disabled:cursor-not-allowed aria-disabled:opacity-50"
                title={actions.count === 0 ? 'Select one or more stacks to use bulk actions' : 'Actions'}
                variant="outline"
            >
                Actions
                <ChevronDown data-icon="inline-end" />
            </Button>
        {/snippet}
    </DropdownMenu.Trigger>
    <DropdownMenu.Content>
        <DropdownMenu.Group>
            {#if getStack}
                <DropdownMenu.Item disabled={!!mergeProblem} onclick={openMerge}>
                    <Merge aria-hidden="true" class="text-muted-foreground" />
                    <span>
                        Merge
                        {#if mergeProblem}<span class="block text-xs">{mergeProblem}</span>{/if}
                    </span>
                </DropdownMenu.Item>
                <DropdownMenu.Separator />
            {/if}
            <StackBulkActionItems {actions} includeDelete />
        </DropdownMenu.Group>
    </DropdownMenu.Content>
</DropdownMenu.Root>
{#if actions.count === 0}
    <span class="sr-only" id={bulkActionsDescriptionId}>Select one or more stacks to use bulk actions.</span>
{/if}

<StackBulkActionDialogs {actions} />
{#if isMergeOpen}
    <MergeStacksDialog bind:open={isMergeOpen} onMerged={() => table.resetRowSelection()} stacks={stacksToMerge} />
{/if}
