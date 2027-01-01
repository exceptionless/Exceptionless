<script lang="ts">
    import { Button } from '#comp/ui/button/index.ts';
    import { Checkbox } from '#comp/ui/checkbox/index.ts';
    import * as Dialog from '#comp/ui/dialog/index.ts';
    import { Label } from '#comp/ui/label/index.ts';
    import * as RadioGroup from '#comp/ui/radio-group/index.ts';

    import type { RelatedStack } from '../../models';

    import { getMessagePattern } from '../../message-pattern';
    import RelatedStackItem from '../related-stack-item.svelte';
    import { StackMergeActions } from '../stack-merge.svelte';

    interface Props {
        /** The stack to keep unless another one is chosen. Defaults to the one with the most events. */
        keepId?: string;
        onMerged?: (keptId: string) => void;
        open: boolean;
        stacks: RelatedStack[];
    }

    let { keepId, onMerged, open = $bindable(), stacks }: Props = $props();
    const componentId = $props.id();
    const actions = new StackMergeActions();

    const sortedStacks = $derived(stacks.toSorted((a, b) => b.total_occurrences - a.total_occurrences));
    let selectedId = $derived(keepId ?? sortedStacks[0]?.id ?? '');
    const pattern = $derived(getMessagePattern(stacks.map((stack) => stack.title)));
    let groupFutureMessages = $state(true);

    async function merge(): Promise<void> {
        const keep = stacks.find((stack) => stack.id === selectedId);
        if (!keep) {
            return;
        }

        const others = stacks.filter((stack) => stack.id !== keep.id);
        if (await actions.merge(keep, others, groupFutureMessages ? pattern : undefined)) {
            open = false;
            onMerged?.(keep.id);
        }
    }
</script>

<Dialog.Root bind:open>
    <Dialog.Content class="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-xl">
        <Dialog.Header>
            <Dialog.Title>Merge {stacks.length} Stacks</Dialog.Title>
            <Dialog.Description>
                All their events, and new ones like them, go to the stack you keep. It keeps its title and status. You can separate them again later.
            </Dialog.Description>
        </Dialog.Header>

        <fieldset class="min-w-0">
            <legend class="mb-2 text-sm font-medium">Keep</legend>
            <RadioGroup.Root bind:value={selectedId} class="gap-0 divide-y rounded-lg border">
                {#each sortedStacks as stack (stack.id)}
                    <Label class="hover:bg-muted/50 flex items-start gap-3 p-3 font-normal" for={`${componentId}-${stack.id}`}>
                        <RadioGroup.Item class="mt-0.5" id={`${componentId}-${stack.id}`} value={stack.id} />
                        <div class="min-w-0 flex-1"><RelatedStackItem plain {stack} /></div>
                    </Label>
                {/each}
            </RadioGroup.Root>
        </fieldset>

        {#if pattern}
            <Label class="flex items-start gap-3 font-normal" for={`${componentId}-pattern`}>
                <Checkbox bind:checked={groupFutureMessages} class="mt-0.5" id={`${componentId}-pattern`} />
                <span class="min-w-0">
                    Also group every new message like <span class="font-mono text-xs break-words">{pattern}</span>
                    <span class="text-muted-foreground block text-xs">Adds a stacking rule to the project.</span>
                </span>
            </Label>
        {/if}

        <Dialog.Footer>
            <Button onclick={() => (open = false)} variant="outline">Cancel</Button>
            <Button disabled={actions.isPending || stacks.length < 2} onclick={merge}>Merge {stacks.length} Stacks</Button>
        </Dialog.Footer>
    </Dialog.Content>
</Dialog.Root>
