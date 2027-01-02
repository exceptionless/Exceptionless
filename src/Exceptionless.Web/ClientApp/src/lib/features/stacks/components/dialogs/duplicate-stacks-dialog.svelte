<script lang="ts">
    import ExieIcon from '#comp/icons/ExieIcon.svelte';
    import { Muted } from '#comp/typography/index.ts';
    import { Badge } from '#comp/ui/badge/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Dialog from '#comp/ui/dialog/index.ts';
    import { findDuplicatesPrompt } from '#features/assistant/assistant-starters.ts';
    import { tryUseAssistantControls } from '#features/assistant/controls.svelte.ts';

    import type { DuplicateStackGroup } from '../../models';

    import { getMessagePattern } from '../../message-pattern';
    import MessagePatternOption from '../message-pattern-option.svelte';
    import RelatedStackItem from '../related-stack-item.svelte';
    import { StackMergeActions } from '../stack-merge.svelte';

    interface Props {
        groups: DuplicateStackGroup[];
        open: boolean;
        /** Say which project a group is from, when the list shows more than one. */
        showProject?: boolean;
    }

    let { groups, open = $bindable(), showProject = false }: Props = $props();
    const assistant = tryUseAssistantControls();
    const mergeActions = new StackMergeActions();

    // Groups whose future messages shouldn't be grouped by their pattern.
    let withoutPattern = $state<Record<string, boolean>>({});

    function askExie(): void {
        open = false;
        assistant?.ask(findDuplicatesPrompt);
    }
</script>

<Dialog.Root bind:open>
    <Dialog.Content class="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-2xl">
        <Dialog.Header>
            <Dialog.Title>Possible Duplicates</Dialog.Title>
            <Dialog.Description>
                These stacks look like the same problem. Merging puts their events, and new ones like them, in one stack. You can separate them again later.
            </Dialog.Description>
        </Dialog.Header>

        <ul class="min-w-0 space-y-3">
            {#each groups as group (group.stack.id)}
                {@const pattern = getMessagePattern([group.stack, ...group.duplicates])}
                <li class="rounded-lg border">
                    <div class="bg-muted/50 flex flex-wrap items-center justify-end gap-2 rounded-t-lg border-b px-3 py-2">
                        {#if showProject && group.project_name}
                            <Badge variant="outline">{group.project_name}</Badge>
                        {/if}
                        <Muted class="min-w-48 flex-1 text-xs wrap-anywhere">{group.duplicates[0]?.reasons.join(' · ')}</Muted>
                        <div class="flex shrink-0 items-center gap-2">
                            <Button
                                aria-label={`Different: ${group.stack.title}`}
                                disabled={mergeActions.isPending}
                                onclick={() => mergeActions.notDuplicates(group.stack, group.duplicates)}
                                size="sm"
                                variant="ghost"
                            >
                                Different
                            </Button>
                            <Button
                                aria-label={`Merge ${group.duplicates.length + 1}: ${group.stack.title}`}
                                disabled={mergeActions.isPending}
                                onclick={() => mergeActions.merge(group.stack, group.duplicates, withoutPattern[group.stack.id] ? undefined : pattern)}
                                size="sm"
                            >
                                Merge {group.duplicates.length + 1}
                            </Button>
                        </div>
                    </div>
                    <ul class="divide-y px-3">
                        {#each [group.stack, ...group.duplicates] as stack (stack.id)}
                            <li class="py-2"><RelatedStackItem {stack} /></li>
                        {/each}
                    </ul>
                    {#if pattern}
                        <MessagePatternOption
                            bind:checked={() => !withoutPattern[group.stack.id], (checked) => (withoutPattern[group.stack.id] = !checked)}
                            class="border-t p-3"
                            {pattern}
                        />
                    {/if}
                </li>
            {:else}
                <li class="text-muted-foreground py-6 text-center text-sm">No duplicates left.</li>
            {/each}
        </ul>

        {#if assistant?.enabled()}
            <div class="flex flex-wrap items-center justify-between gap-2">
                <Muted class="text-xs">Exie can also compare stacks that don't look alike.</Muted>
                <Button data-assistant-trigger onclick={askExie} size="sm" variant="outline">
                    <ExieIcon aria-hidden="true" class="text-primary" />
                    Look Further
                </Button>
            </div>
        {/if}
    </Dialog.Content>
</Dialog.Root>
