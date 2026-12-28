<script lang="ts">
    import { toast } from 'svelte-sonner';

    import Number from '#comp/formatters/number.svelte';
    import * as AlertDialog from '#comp/ui/alert-dialog/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import { getProblemMessage } from '#shared/validation.ts';

    import StackEventScopeNote from './stack-event-scope-note.svelte';

    interface Props {
        count?: number;
        discard: () => Promise<void>;
        /** The action was started from the events list, so it reaches events beyond the selection. */
        fromEvents?: boolean;
        /** The action runs against everything matching the current filter; the count is an estimate. */
        matchingFilter?: boolean;
        open: boolean;
        /** How many events are selected, when the action runs on the stacks of selected events. */
        selectedEventCount?: number;
        stackTitle?: string;
    }

    let { count = 1, discard, fromEvents = false, matchingFilter = false, open = $bindable(), selectedEventCount, stackTitle }: Props = $props();
    let submitting = $state(false);

    async function onSubmit() {
        if (submitting) {
            return;
        }
        submitting = true;
        try {
            await discard();
            open = false;
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to discard the selected stacks.'));
        } finally {
            submitting = false;
        }
    }
</script>

<AlertDialog.Root bind:open>
    <AlertDialog.Content>
        <AlertDialog.Header>
            <AlertDialog.Title>
                {#if matchingFilter}
                    Discard Matching Stacks
                {:else}
                    Discard
                    {#if count === 1}
                        Stack
                    {:else}
                        <Number value={count} /> Stacks
                    {/if}
                {/if}
            </AlertDialog.Title>
            <AlertDialog.Description>
                {#if stackTitle}<strong>{stackTitle}</strong><br />{/if}
                {#if matchingFilter && count > 0}
                    ~<Number value={count} />
                    {count === 1 ? 'stack matches' : 'stacks match'} this filter. The final count may differ.
                {/if}
                Are you sure you want to discard future events for
                {#if matchingFilter && count === 0}
                    the matching stacks?
                {:else if count === 1}
                    this stack?
                {:else}
                    <Number value={count} /> stacks?
                {/if}
                Existing events are kept. To remove them, delete the
                {#if count === 1}stack{:else}stacks{/if}
                instead.
            </AlertDialog.Description>
        </AlertDialog.Header>
        {#if fromEvents}
            <StackEventScopeNote {matchingFilter} {selectedEventCount} stackCount={count} />
        {/if}
        All future occurrences will be discarded and will not count against your event limit.
        <AlertDialog.Footer>
            <AlertDialog.Cancel disabled={submitting}>Cancel</AlertDialog.Cancel>
            <Button variant="destructive" disabled={submitting} onclick={onSubmit}>
                {#if matchingFilter}
                    Discard Matching Stacks
                {:else}
                    Discard
                    {#if count === 1}
                        Stack
                    {:else}
                        <Number value={count} /> Stacks
                    {/if}
                {/if}
            </Button>
        </AlertDialog.Footer>
    </AlertDialog.Content>
</AlertDialog.Root>
