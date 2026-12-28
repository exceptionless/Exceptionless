<script module lang="ts">
    type TData = RowData;
</script>

<script generics="TData extends RowData" lang="ts">
    import ChevronDown from '@lucide/svelte/icons/chevron-down';
    import { type RowData, type StockFeatures, type Table } from '@tanstack/svelte-table';

    import type { AllMatchingTarget } from '#features/shared/all-matching-selection.svelte.ts';

    import { Button } from '#comp/ui/button/index.ts';
    import * as DropdownMenu from '#comp/ui/dropdown-menu/index.ts';

    import StackBulkActionDialogs from './stack-bulk-action-dialogs.svelte';
    import StackBulkActionItems from './stack-bulk-action-items.svelte';
    import { StackBulkActions } from './stack-bulk-actions.svelte.ts';

    interface Props {
        /** When set, actions run against the filter instead of the selected rows. */
        allMatching?: AllMatchingTarget;
        /** Called once an all-matching action was started, so the selection can be cleared. */
        onAllMatchingStarted?: () => void;
        table: Table<StockFeatures, TData>;
    }

    let { allMatching, onAllMatchingStarted, table }: Props = $props();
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
            <StackBulkActionItems {actions} includeDelete />
        </DropdownMenu.Group>
    </DropdownMenu.Content>
</DropdownMenu.Root>
{#if actions.count === 0}
    <span class="sr-only" id={bulkActionsDescriptionId}>Select one or more stacks to use bulk actions.</span>
{/if}

<StackBulkActionDialogs {actions} />
