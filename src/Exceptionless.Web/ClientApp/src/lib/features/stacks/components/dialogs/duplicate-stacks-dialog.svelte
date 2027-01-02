<script lang="ts">
    import { resolve } from '$app/paths';
    import { tick } from 'svelte';

    import ExieIcon from '#comp/icons/ExieIcon.svelte';
    import { A, Muted } from '#comp/typography/index.ts';
    import { Badge } from '#comp/ui/badge/index.ts';
    import { Button } from '#comp/ui/button/index.ts';
    import * as Dialog from '#comp/ui/dialog/index.ts';
    import { Spinner } from '#comp/ui/spinner/index.ts';
    import { findDuplicatesPrompt } from '#features/assistant/assistant-starters.ts';
    import { tryUseAssistantControls } from '#features/assistant/controls.svelte.ts';

    import type { DuplicateStackGroup, SimilarStack } from '../../models';

    import { getMessagePattern } from '../../message-pattern';
    import MessagePatternOption from '../message-pattern-option.svelte';
    import RelatedStackItem from '../related-stack-item.svelte';
    import { StackMergeActions } from '../stack-merge.svelte';

    interface HandledGroup {
        group: DuplicateStackGroup;
        /** Where it was in the list, so the ones below it stay where they are. */
        index: number;
        /** What someone decided. Undefined when they took it back. */
        result?: 'different' | 'merged';
    }

    interface Props {
        groups: DuplicateStackGroup[];
        isLoading?: boolean;
        open: boolean;
        /** Say which project a group is from, when the list shows more than one. */
        showProject?: boolean;
    }

    let { groups, isLoading = false, open = $bindable(), showProject = false }: Props = $props();
    const componentId = $props.id();
    const assistant = tryUseAssistantControls();
    const mergeActions = new StackMergeActions();

    // Groups whose future messages shouldn't be grouped by their pattern.
    let withoutPattern = $state<Record<string, boolean>>({});
    let content = $state<HTMLElement | null>(null);
    // The button that was pressed. Ends with the change itself, so the button that takes its place can have the focus.
    let saving = $state<{ action: 'different' | 'merged' | 'undo'; id: string }>();

    // What was decided since the dialog opened. It stays in the list with an Undo.
    let handled = $state.raw<HandledGroup[]>([]);
    const items = $derived.by(() => {
        const handledIds = new Set(handled.map((item) => item.group.stack.id));
        const list: Omit<HandledGroup, 'index'>[] = groups
            .filter((group) => !handledIds.has(group.stack.id))
            .map((group) => ({
                group
            }));
        for (const item of handled) {
            list.splice(item.index, 0, item);
        }

        return list;
    });

    function askExie(): void {
        open = false;
        assistant?.ask(findDuplicatesPrompt);
    }

    async function decide(group: DuplicateStackGroup, index: number, result: 'different' | 'merged'): Promise<void> {
        const options = {
            quiet: true
        };
        saving = {
            action: result,
            id: group.stack.id
        };
        const isDone =
            result === 'merged'
                ? await mergeActions.merge(group.stack, group.duplicates, getChosenPattern(group), options)
                : await mergeActions.notDuplicates(group.stack, group.duplicates, options);
        saving = undefined;
        if (isDone) {
            await setResult(group, index, result);
        }
    }

    function getChosenPattern(group: DuplicateStackGroup): string | undefined {
        return withoutPattern[group.stack.id] ? undefined : getMessagePattern([group.stack, ...group.duplicates]);
    }

    /** What goes for the whole group is said once, above it. */
    function getSharedReasons(group: DuplicateStackGroup): string[] {
        return group.duplicates[0]?.reasons.filter((reason) => group.duplicates.every((duplicate) => duplicate.reasons.includes(reason))) ?? [];
    }

    function isSaving(action: 'different' | 'merged' | 'undo', id: string): boolean {
        return saving?.action === action && saving.id === id;
    }

    /** Leaves one stack out of a group of more than two. The message about it has the Undo. */
    async function leaveOut(group: DuplicateStackGroup, duplicate: SimilarStack): Promise<void> {
        saving = {
            action: 'different',
            id: duplicate.id
        };
        const isDone = await mergeActions.notDuplicates(group.stack, [duplicate]);
        saving = undefined;
        if (isDone) {
            await tick();
            document.getElementById(`${componentId}-${group.stack.id}`)?.focus();
        }
    }

    /** The first button would say that the first stacks are different. */
    function onOpenAutoFocus(event: Event): void {
        event.preventDefault();
        content?.focus();
    }

    async function setResult(group: DuplicateStackGroup, index: number, result?: 'different' | 'merged'): Promise<void> {
        handled = [
            ...handled.filter((item) => item.group.stack.id !== group.stack.id),
            {
                group,
                index,
                result
            }
        ].sort((a, b) => a.index - b.index);

        // The button that was pressed is gone.
        await tick();
        document.getElementById(`${componentId}-${group.stack.id}`)?.focus();
    }

    async function undo(group: DuplicateStackGroup, index: number, result: 'different' | 'merged'): Promise<void> {
        const options = {
            quiet: true
        };
        saving = {
            action: 'undo',
            id: group.stack.id
        };
        const isDone =
            result === 'merged'
                ? await mergeActions.undoMerge(group.stack, group.duplicates, getChosenPattern(group), options)
                : await mergeActions.undoNotDuplicates(group.stack, group.duplicates, options);
        saving = undefined;
        if (isDone) {
            await setResult(group, index);
        }
    }
</script>

<Dialog.Root bind:open>
    <Dialog.Content bind:ref={content} {onOpenAutoFocus} class="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-2xl">
        <Dialog.Header>
            <Dialog.Title>Possible Duplicates</Dialog.Title>
            <Dialog.Description>
                These stacks look like the same problem. Merging puts their events, and new ones like them, in one stack. You can separate them again later.
            </Dialog.Description>
        </Dialog.Header>

        {#if assistant?.enabled()}
            <div class="flex flex-wrap items-center justify-between gap-2">
                <Muted class="text-xs">Exie can also compare stacks that don't look alike.</Muted>
                <Button data-assistant-trigger onclick={askExie} size="sm" variant="outline">
                    <ExieIcon aria-hidden="true" class="text-primary" />
                    Look Further
                </Button>
            </div>
        {/if}

        <ul class="min-w-0 space-y-3">
            {#each items as { group, result }, index (group.stack.id)}
                {@const pattern = getMessagePattern([group.stack, ...group.duplicates])}
                {@const sharedReasons = getSharedReasons(group)}
                <li class="rounded-lg border">
                    {#if result}
                        <div class="flex items-center justify-between gap-3 px-3 py-2">
                            <div class="min-w-0 text-sm wrap-anywhere">
                                {result === 'merged' ? `Merged ${group.duplicates.length + 1} stacks into` : 'Kept as different problems:'}
                                <A
                                    href={resolve('/(app)/stack/[stackId=objectid]', {
                                        stackId: group.stack.id
                                    })}
                                >
                                    {(result === 'merged' && getChosenPattern(group)) || group.stack.title}
                                </A>
                            </div>
                            <Button
                                aria-label={`Undo: ${group.stack.title}`}
                                disabled={!!saving}
                                id={`${componentId}-${group.stack.id}`}
                                onclick={() => undo(group, index, result)}
                                size="sm"
                                variant="outline"
                            >
                                {#if isSaving('undo', group.stack.id)}<Spinner />{/if}
                                Undo
                            </Button>
                        </div>
                    {:else}
                        <div class="bg-muted/50 flex flex-wrap items-center justify-end gap-2 rounded-t-lg border-b px-3 py-2">
                            {#if showProject && group.project_name}
                                <Badge variant="outline">{group.project_name}</Badge>
                            {/if}
                            <Muted class="min-w-48 flex-1 text-xs wrap-anywhere">
                                {sharedReasons.join(' · ') || `${group.duplicates.length + 1} stacks look alike`}
                            </Muted>
                            <div class="flex shrink-0 items-center gap-2">
                                <Button
                                    aria-label={`${group.duplicates.length > 1 ? 'All different' : 'Different'}: ${group.stack.title}`}
                                    disabled={!!saving}
                                    onclick={() => decide(group, index, 'different')}
                                    size="sm"
                                    variant="ghost"
                                >
                                    {#if isSaving('different', group.stack.id)}<Spinner />{/if}
                                    {group.duplicates.length > 1 ? 'All Different' : 'Different'}
                                </Button>
                                <Button
                                    aria-label={`Merge ${group.duplicates.length + 1}: ${group.stack.title}`}
                                    disabled={!!saving}
                                    id={`${componentId}-${group.stack.id}`}
                                    onclick={() => decide(group, index, 'merged')}
                                    size="sm"
                                >
                                    {#if isSaving('merged', group.stack.id)}<Spinner />{/if}
                                    Merge {group.duplicates.length + 1}
                                </Button>
                            </div>
                        </div>
                        <ul class="divide-y px-3">
                            <li class="py-2"><RelatedStackItem stack={group.stack} /></li>
                            {#each group.duplicates as duplicate (duplicate.id)}
                                <li class="py-2">
                                    <RelatedStackItem
                                        actions={group.duplicates.length > 1 ? leaveOutButton : undefined}
                                        reasons={duplicate.reasons.filter((reason) => !sharedReasons.includes(reason))}
                                        stack={duplicate}
                                    />
                                    {#snippet leaveOutButton()}
                                        <Button
                                            aria-label={`Different: ${duplicate.title}`}
                                            disabled={!!saving}
                                            onclick={() => leaveOut(group, duplicate)}
                                            size="sm"
                                            variant="ghost"
                                        >
                                            {#if isSaving('different', duplicate.id)}<Spinner />{/if}
                                            Different
                                        </Button>
                                    {/snippet}
                                </li>
                            {/each}
                        </ul>
                        {#if pattern}
                            <MessagePatternOption
                                bind:checked={() => !withoutPattern[group.stack.id], (checked) => (withoutPattern[group.stack.id] = !checked)}
                                class="border-t p-3"
                                {pattern}
                            />
                        {/if}
                    {/if}
                </li>
            {:else}
                <li class="text-muted-foreground py-6 text-center text-sm">
                    {isLoading ? 'Comparing your stacks…' : 'No stacks look like the same problem right now.'}
                </li>
            {/each}
        </ul>
    </Dialog.Content>
</Dialog.Root>
