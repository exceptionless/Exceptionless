<script lang="ts">
    import { resolve } from '$app/paths';

    import { A, Muted } from '#comp/typography/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Dialog from '#comp/ui/dialog/index.ts';
    import { Skeleton } from '#comp/ui/skeleton/index.ts';
    import * as Table from '#comp/ui/table/index.ts';

    import type { SimilarStack, Stack } from '../../models';

    import { getStackGroupingQuery } from '../../api.svelte';
    import RelatedStackItem from '../related-stack-item.svelte';
    import { StackMergeActions } from '../stack-merge.svelte';

    interface Props {
        /** Merging can need a choice, so the caller opens the merge dialog. */
        merge: (duplicate: SimilarStack) => void;
        open: boolean;
        stack: Stack;
    }

    let { merge, open = $bindable(), stack }: Props = $props();
    const mergeActions = new StackMergeActions();

    const groupingQuery = getStackGroupingQuery({
        route: {
            get id() {
                return stack.id;
            }
        }
    });

    /** A log stack can hold a hundred merged ones that only differ in a name. */
    const COLLAPSED_MERGED_STACKS = 5;
    let showAllMerged = $state(false);

    const grouping = $derived(groupingQuery.data);
    const mergedStacks = $derived(showAllMerged ? grouping?.merged_stacks : grouping?.merged_stacks.slice(0, COLLAPSED_MERGED_STACKS));
    const mergedCount = $derived(grouping?.merged_stacks.length ?? 0);
    // Set when the stack was named after the part its messages have in common, such as "Customer * signed in".
    const originalMessage = $derived(stack.signature_info?.['TitleBeforeMerge']);
    const signatureEntries = $derived(Object.entries(stack.signature_info ?? {}).filter(([key]) => !key.endsWith('BeforeMerge')));
</script>

<Dialog.Root bind:open>
    <Dialog.Content class="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-2xl">
        <Dialog.Header>
            <Dialog.Title>Why These Events Are Together</Dialog.Title>
            <Dialog.Description class="wrap-anywhere">
                {#if grouping}
                    {grouping.explanation}
                {:else if groupingQuery.isError}
                    Unable to load how this stack is grouped.
                {:else}
                    <Skeleton class="h-5 w-2/3" />
                {/if}
            </Dialog.Description>
        </Dialog.Header>

        {#if grouping?.duplicates.length}
            <section class="min-w-0">
                <h3 class="mb-2 text-sm font-medium">Might Be the Same Problem</h3>
                <ul class="divide-y rounded-lg border">
                    {#each grouping.duplicates as duplicate (duplicate.id)}
                        <li class="p-3">
                            <RelatedStackItem reasons={duplicate.reasons} stack={duplicate}>
                                {#snippet actions()}
                                    <Button
                                        aria-label={`Different from ${duplicate.title}`}
                                        disabled={mergeActions.isPending}
                                        onclick={() => mergeActions.notDuplicates(stack, [duplicate])}
                                        size="sm"
                                        variant="ghost"
                                    >
                                        Different
                                    </Button>
                                    <Button
                                        aria-label={`Merge with ${duplicate.title}`}
                                        disabled={mergeActions.isPending}
                                        onclick={() => merge(duplicate)}
                                        size="sm"
                                        variant="outline"
                                    >
                                        Merge
                                    </Button>
                                {/snippet}
                            </RelatedStackItem>
                        </li>
                    {/each}
                </ul>
            </section>
        {/if}

        {#if mergedCount > 0}
            <section class="min-w-0">
                <h3 class="text-sm font-medium">Merged Into This Stack</h3>
                <Muted class="mb-2 text-xs">
                    {#if originalMessage}
                        These messages only differ where the title has a *. New ones like them come here too. Separate one to give it a stack of its own.
                    {:else}
                        Their events are here, and new ones come here too. Separate one to give it a stack of its own.
                    {/if}
                </Muted>
                <ul class="divide-y rounded-lg border">
                    {#if originalMessage}
                        <li class="p-3">
                            <div class="line-clamp-2 text-sm font-medium wrap-anywhere" title={originalMessage}>{originalMessage}</div>
                            <div class="text-muted-foreground text-xs">What this stack started with</div>
                        </li>
                    {/if}
                    {#each mergedStacks as merged (merged.id)}
                        <li class="p-3">
                            <RelatedStackItem plain stack={merged}>
                                {#snippet actions()}
                                    <Button
                                        aria-label={`Separate ${merged.title}`}
                                        disabled={mergeActions.isPending}
                                        onclick={() => mergeActions.separate(stack, merged)}
                                        size="sm"
                                        variant="outline"
                                    >
                                        Separate
                                    </Button>
                                {/snippet}
                            </RelatedStackItem>
                        </li>
                    {/each}
                </ul>
                {#if !showAllMerged && mergedCount > COLLAPSED_MERGED_STACKS}
                    <Button class="mt-1 h-auto p-0 text-xs" onclick={() => (showAllMerged = true)} variant="link">
                        Show all {mergedCount}
                    </Button>
                {/if}
            </section>
        {/if}

        {#if grouping?.previous_stack}
            <section class="min-w-0">
                <h3 class="mb-2 text-sm font-medium">Split From</h3>
                <div class="rounded-lg border p-3">
                    <RelatedStackItem stack={grouping.previous_stack} />
                </div>
                <Muted class="mt-1 text-xs">That stack held more than one problem. This one started with its status, links and description.</Muted>
            </section>
        {/if}

        {#if grouping?.not_duplicates.length}
            <details class="min-w-0 text-sm">
                <summary class="text-muted-foreground hover:text-foreground cursor-pointer">Marked as different ({grouping.not_duplicates.length})</summary>
                <ul class="mt-2 divide-y rounded-lg border">
                    {#each grouping.not_duplicates as different (different.id)}
                        <li class="p-3">
                            <RelatedStackItem stack={different}>
                                {#snippet actions()}
                                    <Button
                                        aria-label={`Suggest ${different.title} again`}
                                        disabled={mergeActions.isPending}
                                        onclick={() => mergeActions.undoNotDuplicates(stack, [different])}
                                        size="sm"
                                        variant="outline"
                                    >
                                        Suggest Again
                                    </Button>
                                {/snippet}
                            </RelatedStackItem>
                        </li>
                    {/each}
                </ul>
                <Muted class="mt-1 text-xs">These aren't suggested as duplicates or merged automatically.</Muted>
            </details>
        {/if}

        {#if signatureEntries.length > 0}
            <details class="min-w-0 text-sm">
                <summary class="text-muted-foreground hover:text-foreground cursor-pointer">Stacking values</summary>
                <Table.Root class="mt-2">
                    <Table.Body>
                        {#each signatureEntries as [key, value] (key)}
                            <Table.Row>
                                <Table.Head class="w-40 font-semibold whitespace-nowrap">{key}</Table.Head>
                                <Table.Cell class="break-all whitespace-normal">{value}</Table.Cell>
                            </Table.Row>
                        {/each}
                    </Table.Body>
                </Table.Root>
            </details>
        {/if}

        <Muted class="text-xs">
            Not grouped the way you want? <A
                href={`${resolve('/(app)/project/[projectId]/settings', {
                    projectId: stack.project_id
                })}#error-stacking`}
            >
                Change this project's stacking
            </A>.
        </Muted>
    </Dialog.Content>
</Dialog.Root>
