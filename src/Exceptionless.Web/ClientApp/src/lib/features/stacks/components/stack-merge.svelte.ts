import { toast } from 'svelte-sonner';

import { getProblemMessage } from '#shared/validation.ts';

import type { RelatedStack } from '../models';

import { postMarkNotDuplicates, postMergeStacks, postSeparateStack } from '../api.svelte';

/**
 * Merges, separates and tells stacks apart, with the same messages wherever it's done. Create it while a component
 * initializes.
 */
export class StackMergeActions {
    public get isPending(): boolean {
        return this.#merge.isPending || this.#notDuplicates.isPending || this.#separate.isPending;
    }

    readonly #merge = postMergeStacks();
    readonly #notDuplicates = postMarkNotDuplicates();
    readonly #separate = postSeparateStack();

    /** Merges the stacks into the one to keep. Returns whether it worked. */
    public async merge(stack: Pick<RelatedStack, 'id'>, others: Pick<RelatedStack, 'id'>[], messagePattern?: string): Promise<boolean> {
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

        const count = others.length + 1;
        toast.success(`Merged ${count} stacks. Their events are moving now.`, {
            action: {
                label: 'Undo',
                onClick: () => void this.#undo(stack.id, others)
            }
        });
        return true;
    }

    /** Stops suggesting the stacks as duplicates of each other. Returns whether it worked. */
    public async notDuplicates(stack: Pick<RelatedStack, 'id'>, others: Pick<RelatedStack, 'id'>[]): Promise<boolean> {
        try {
            await this.#notDuplicates.mutateAsync({
                id: stack.id,
                stackIds: others.map((other) => other.id)
            });
            return true;
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to save that these stacks are different.'));
            return false;
        }
    }

    /** Brings a merged stack back. Returns whether it worked. */
    public async separate(stack: Pick<RelatedStack, 'id'>, merged: Pick<RelatedStack, 'id'>): Promise<boolean> {
        try {
            await this.#separate.mutateAsync({
                id: stack.id,
                stackId: merged.id
            });
            toast.success('Separated the stack. Its events are moving back now.');
            return true;
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to separate the stack.'));
            return false;
        }
    }

    async #undo(id: string, others: Pick<RelatedStack, 'id'>[]): Promise<void> {
        try {
            for (const other of others) {
                await this.#separate.mutateAsync({
                    id,
                    stackId: other.id
                });
            }

            toast.success('The stacks are separate again.');
        } catch (error) {
            toast.error(getProblemMessage(error, 'Unable to undo the merge.'));
        }
    }
}
