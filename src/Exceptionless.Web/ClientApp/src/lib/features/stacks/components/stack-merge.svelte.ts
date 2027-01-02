import { goto } from '$app/navigation';
import { resolve } from '$app/paths';
import { toast } from 'svelte-sonner';

import { getProblemMessage } from '#shared/validation.ts';

import type { RelatedStack } from '../models';

import { deleteNotDuplicates, postMarkNotDuplicates, postMergeStacks, postSeparateStack } from '../api.svelte';

/** Set when the caller says itself that it worked, and offers to undo it. */
export interface StackMergeOptions {
    quiet?: boolean;
}

type StackRef = Pick<RelatedStack, 'id' | 'title'>;

/**
 * Merges, separates and tells stacks apart, with the same messages wherever it's done. Create it while a component
 * initializes.
 */
export class StackMergeActions {
    public get isPending(): boolean {
        return this.#merge.isPending || this.#notDuplicates.isPending || this.#separate.isPending || this.#suggestAgain.isPending;
    }

    readonly #merge = postMergeStacks();
    readonly #notDuplicates = postMarkNotDuplicates();
    readonly #separate = postSeparateStack();
    readonly #suggestAgain = deleteNotDuplicates();

    /** Merges the stacks into the one to keep. Returns whether it worked. */
    public async merge(stack: StackRef, others: StackRef[], messagePattern?: string, { quiet }: StackMergeOptions = {}): Promise<boolean> {
        try {
            await this.#merge.mutateAsync({
                id: stack.id,
                message_pattern: messagePattern,
                stack_ids: others.map((other) => other.id)
            });
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to merge the stacks.'));
            return false;
        }

        if (!quiet) {
            toast.success(`Merged ${others.length + 1} stacks into “${shorten(messagePattern ?? stack.title)}”.`, {
                action: {
                    label: 'Undo',
                    onClick: () => void this.undoMerge(stack, others, messagePattern)
                },
                duration: UNDO_DURATION_MS
            });
        }

        return true;
    }

    /** Stops suggesting any of the stacks as a duplicate of another one of them. Returns whether it worked. */
    public async notDuplicates(stack: StackRef, others: StackRef[], { quiet }: StackMergeOptions = {}): Promise<boolean> {
        try {
            await this.#forEachPair(stack, others, (params) => this.#notDuplicates.mutateAsync(params));
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to save that these stacks are different.'));
            return false;
        }

        if (!quiet) {
            toast.success("These stacks won't be suggested as duplicates again.", {
                action: {
                    label: 'Undo',
                    onClick: () => void this.undoNotDuplicates(stack, others)
                },
                duration: UNDO_DURATION_MS
            });
        }

        return true;
    }

    /** Brings a merged stack back. Returns whether it worked. */
    public async separate(stack: StackRef, merged: StackRef): Promise<boolean> {
        try {
            await this.#separate.mutateAsync({
                id: stack.id,
                stackId: merged.id
            });
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to separate the stack.'));
            return false;
        }

        toast.success(`“${shorten(merged.title)}” is a stack of its own again. Its events are moving back now.`, {
            action: {
                label: 'Open',
                onClick: () =>
                    void goto(
                        resolve('/(app)/stack/[stackId=objectid]', {
                            stackId: merged.id
                        })
                    )
            }
        });
        return true;
    }

    /** Takes a merge back. Returns whether it worked. */
    public async undoMerge(stack: StackRef, others: StackRef[], messagePattern?: string, { quiet }: StackMergeOptions = {}): Promise<boolean> {
        try {
            for (const other of others) {
                await this.#separate.mutateAsync({
                    id: stack.id,
                    stackId: other.id
                });
            }

            // Separating says that the stacks are different, and undoing a click doesn't. Without that, a pattern could group them by itself.
            if (!messagePattern) {
                await this.#suggestAgain.mutateAsync({
                    id: stack.id,
                    stackIds: others.map((other) => other.id)
                });
            }
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to undo the merge.'));
            return false;
        }

        if (!quiet) {
            toast.success('The stacks are separate again.');
        }

        return true;
    }

    /** Lets the stacks be suggested as duplicates again. Returns whether it worked. */
    public async undoNotDuplicates(stack: StackRef, others: StackRef[], { quiet }: StackMergeOptions = {}): Promise<boolean> {
        try {
            await this.#forEachPair(stack, others, (params) => this.#suggestAgain.mutateAsync(params));
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to undo that these stacks are different.'));
            return false;
        }

        if (!quiet) {
            toast.success('These stacks can be suggested as duplicates again.');
        }

        return true;
    }

    /** Either stack of a pair can remember what was decided, so the last one has nothing left to say. */
    async #forEachPair(stack: StackRef, others: StackRef[], action: (params: { id: string; stackIds: string[] }) => Promise<void>): Promise<void> {
        const ids = [stack, ...others].map((item) => item.id);
        for (let index = 0; index < ids.length - 1; index++) {
            await action({
                id: ids[index]!,
                stackIds: ids.slice(index + 1)
            });
        }
    }
}

const MAX_TITLE_LENGTH = 60;
// Long enough to read the message and change your mind.
const UNDO_DURATION_MS = 10_000;

function shorten(value: string): string {
    const title = value.replace(/\.$/, '');
    return title.length > MAX_TITLE_LENGTH ? `${title.slice(0, MAX_TITLE_LENGTH).trimEnd()}…` : title;
}
