<script lang="ts">
    import { Muted } from '#comp/typography/index.ts';
    import { Badge } from '#comp/ui/badge/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import { Checkbox } from '#comp/ui/checkbox/index.ts';
    import * as Dialog from '#comp/ui/dialog/index.ts';
    import { Label } from '#comp/ui/label/index.ts';

    import type { DuplicateStackGroup } from '../../models';

    import { getMessagePattern } from '../../message-pattern';
    import RelatedStackItem from '../related-stack-item.svelte';
    import { StackMergeActions } from '../stack-merge.svelte';

    interface Props {
        groups: DuplicateStackGroup[];
        open: boolean;
        /** Say which project a group is from, when the list shows more than one. */
        showProject?: boolean;
    }

    let { groups, open = $bindable(), showProject = false }: Props = $props();
    const componentId = $props.id();
    const mergeActions = new StackMergeActions();

    // Groups whose future messages shouldn't be grouped by their pattern.
    let withoutPattern = $state<Record<string, boolean>>({});

    function getPattern(group: DuplicateStackGroup): string | undefined {
        return getMessagePattern([group.stack, ...group.duplicates].map((stack) => stack.title));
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

        <ul class="space-y-3">
            {#each groups as group (group.stack.id)}
                {@const pattern = getPattern(group)}
                <li class="rounded-lg border">
                    <div class="bg-muted/50 flex items-center gap-2 rounded-t-lg border-b px-3 py-2">
                        {#if showProject && group.project_name}
                            <Badge variant="outline">{group.project_name}</Badge>
                        {/if}
                        <Muted class="min-w-0 flex-1 truncate text-xs">{group.duplicates[0]?.reasons.join(' · ')}</Muted>
                        <Button
                            disabled={mergeActions.isPending}
                            onclick={() => mergeActions.notDuplicates(group.stack, group.duplicates)}
                            size="sm"
                            variant="ghost"
                        >
                            Different
                        </Button>
                        <Button
                            disabled={mergeActions.isPending}
                            onclick={() => mergeActions.merge(group.stack, group.duplicates, withoutPattern[group.stack.id] ? undefined : pattern)}
                            size="sm"
                        >
                            Merge {group.duplicates.length + 1}
                        </Button>
                    </div>
                    <ul class="divide-y px-3">
                        {#each [group.stack, ...group.duplicates] as stack (stack.id)}
                            <li class="py-2"><RelatedStackItem {stack} /></li>
                        {/each}
                    </ul>
                    {#if pattern}
                        <Label class="flex items-start gap-3 border-t p-3 font-normal" for={`${componentId}-${group.stack.id}`}>
                            <Checkbox
                                bind:checked={() => !withoutPattern[group.stack.id], (checked) => (withoutPattern[group.stack.id] = !checked)}
                                class="mt-0.5"
                                id={`${componentId}-${group.stack.id}`}
                            />
                            <span class="min-w-0 text-sm">
                                Also group every new message like <span class="font-mono text-xs break-words">{pattern}</span>
                            </span>
                        </Label>
                    {/if}
                </li>
            {:else}
                <li class="text-muted-foreground py-6 text-center text-sm">No duplicates left.</li>
            {/each}
        </ul>
    </Dialog.Content>
</Dialog.Root>
