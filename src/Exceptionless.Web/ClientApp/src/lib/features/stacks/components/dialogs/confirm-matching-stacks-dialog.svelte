<script lang="ts">
    import { toast } from 'svelte-sonner';

    import Number from '#comp/formatters/number.svelte';
    import * as AlertDialog from '#comp/ui/alert-dialog/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import { getProblemMessage } from '#shared/validation.ts';

    import StackEventScopeNote from './stack-event-scope-note.svelte';

    interface Props {
        /** The verb of the title and button, e.g. "Mark" in "Mark Matching Stacks Ignored". */
        action: string;
        confirm: () => Promise<void>;
        /** How many stacks the action changes; an estimate when it runs against everything matching the filter. */
        count: number;
        /** What the chosen option does, e.g. how long a snooze lasts. */
        detail?: string;
        /** The action was started from the events list, so it reaches events beyond the selection. */
        fromEvents?: boolean;
        /** The action only changes future occurrences, not existing events. */
        futureOccurrencesOnly?: boolean;
        /** The action runs against everything matching the filter instead of selected stacks. */
        matchingFilter?: boolean;
        open: boolean;
        /** What the stacks become, e.g. "Ignored" in "Mark Matching Stacks Ignored". */
        outcome?: string;
        /** How many events are selected, when the action runs on the stacks of selected events. */
        selectedEventCount?: number;
    }

    let {
        action,
        confirm,
        count,
        detail,
        fromEvents = false,
        futureOccurrencesOnly = false,
        matchingFilter = true,
        open = $bindable(),
        outcome,
        selectedEventCount
    }: Props = $props();
    let submitting = $state(false);

    async function onSubmit() {
        if (submitting) {
            return;
        }

        submitting = true;
        try {
            await confirm();
            open = false;
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to start the operation.'));
        } finally {
            submitting = false;
        }
    }
</script>

{#snippet title()}
    {action}
    {#if matchingFilter}
        Matching Stacks
    {:else if count === 1}
        Stack
    {:else}
        <Number value={count} /> Stacks
    {/if}
    {outcome ?? ''}
{/snippet}

<AlertDialog.Root bind:open>
    <AlertDialog.Content>
        <AlertDialog.Header>
            <AlertDialog.Title>{@render title()}</AlertDialog.Title>
            <AlertDialog.Description>
                {#if matchingFilter && count > 0}
                    ~<Number value={count} />
                    {count === 1 ? 'stack matches' : 'stacks match'} this filter. The final count may differ.
                {/if}
                {#if detail}
                    {detail}
                {/if}
            </AlertDialog.Description>
        </AlertDialog.Header>
        {#if fromEvents}
            <StackEventScopeNote {futureOccurrencesOnly} {matchingFilter} {selectedEventCount} stackCount={count} />
        {/if}
        <AlertDialog.Footer>
            <AlertDialog.Cancel disabled={submitting}>Cancel</AlertDialog.Cancel>
            <Button disabled={submitting} onclick={onSubmit}>{@render title()}</Button>
        </AlertDialog.Footer>
    </AlertDialog.Content>
</AlertDialog.Root>
