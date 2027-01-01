<script lang="ts">
    import Layers from '@lucide/svelte/icons/layers';

    import * as Alert from '#comp/ui/alert/index.ts';
    import { Button } from '#comp/ui/button/index.ts';

    import type { SimilarStack, Stack } from '../models';

    import RelatedStackItem from './related-stack-item.svelte';
    import { StackMergeActions } from './stack-merge.svelte';

    interface Props {
        duplicates: SimilarStack[];
        merge: (duplicate: SimilarStack) => void;
        showAll: () => void;
        stack: Stack;
    }

    let { duplicates, merge, showAll, stack }: Props = $props();
    const mergeActions = new StackMergeActions();
    const duplicate = $derived(duplicates[0]);
</script>

{#if duplicate}
    <Alert.Root variant="information">
        <Layers aria-hidden="true" />
        <Alert.Title>This might be the same problem</Alert.Title>
        <Alert.Description class="min-w-0 space-y-2">
            <RelatedStackItem reasons={duplicate.reasons} stack={duplicate}>
                {#snippet actions()}
                    <Button disabled={mergeActions.isPending} onclick={() => mergeActions.notDuplicates(stack, [duplicate])} size="sm" variant="ghost">
                        Different
                    </Button>
                    <Button disabled={mergeActions.isPending} onclick={() => merge(duplicate)} size="sm" variant="outline">Merge</Button>
                {/snippet}
            </RelatedStackItem>
            {#if duplicates.length > 1}
                <Button class="h-auto p-0 text-xs" onclick={showAll} variant="link">Show {duplicates.length - 1} more</Button>
            {/if}
        </Alert.Description>
    </Alert.Root>
{/if}
