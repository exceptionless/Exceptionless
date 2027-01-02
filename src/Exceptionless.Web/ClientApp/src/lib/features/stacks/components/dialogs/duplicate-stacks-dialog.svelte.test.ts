import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({ merge: vi.fn(), notDuplicates: vi.fn(), separate: vi.fn(), suggestAgain: vi.fn() }));
const toast = vi.hoisted(() => ({ error: vi.fn(), success: vi.fn() }));

vi.mock('$app/navigation', () => ({ goto: vi.fn() }));
vi.mock('svelte-sonner', () => ({ toast }));
vi.mock('../../api.svelte', () => ({
    deleteNotDuplicates: () => ({ isPending: false, mutateAsync: mocks.suggestAgain }),
    postMarkNotDuplicates: () => ({ isPending: false, mutateAsync: mocks.notDuplicates }),
    postMergeStacks: () => ({ isPending: false, mutateAsync: mocks.merge }),
    postSeparateStack: () => ({ isPending: false, mutateAsync: mocks.separate })
}));

import { findDuplicatesPrompt } from '#features/assistant/assistant-starters.ts';
import { ASSISTANT_CONTROLS_CONTEXT_KEY } from '#features/assistant/controls.svelte.ts';

import type { DuplicateStackGroup } from '../../models';

import DuplicateStacksDialog from './duplicate-stacks-dialog.svelte';

function createGroup(titles: [string, string]): DuplicateStackGroup {
    const [stack, duplicate] = titles.map((title, index) => ({
        first_occurrence: '2026-01-01T00:00:00Z',
        id: `507f1f77bcf86cd79943901${index}`,
        last_occurrence: '2026-01-02T00:00:00Z',
        status: 'open',
        title,
        total_occurrences: 10 - index,
        type: 'log'
    }));
    return {
        duplicates: [{ ...duplicate, reasons: ['Same message'] }],
        project_id: 'project-id',
        project_name: 'Acme Web',
        stack
    } as DuplicateStackGroup;
}

describe('DuplicateStacksDialog', () => {
    beforeEach(() => {
        mocks.merge.mockResolvedValue({});
        mocks.notDuplicates.mockResolvedValue(undefined);
        mocks.separate.mockResolvedValue({});
        mocks.suggestAgain.mockResolvedValue(undefined);
    });

    afterEach(async () => {
        cleanup();
        vi.resetAllMocks();
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    it('says why the stacks look alike and merges them in one click', async () => {
        // Arrange
        render(DuplicateStacksDialog, { groups: [createGroup(['Checkout failed', 'Payment timed out'])], open: true });
        const text = screen.getByRole('dialog').textContent;

        // Act
        await fireEvent.click(screen.getByRole('button', { name: /^Merge 2/ }));

        // Assert
        expect(text).toContain('Same message');
        expect(text).not.toContain('Acme Web');
        await waitFor(() =>
            expect(mocks.merge).toHaveBeenCalledExactlyOnceWith({
                id: '507f1f77bcf86cd799439010',
                message_pattern: undefined,
                stack_ids: ['507f1f77bcf86cd799439011']
            })
        );
    });

    it('closes and asks Exie for duplicates that do not look alike', async () => {
        // Arrange
        const ask = vi.fn();
        render(DuplicateStacksDialog, {
            context: new Map([[ASSISTANT_CONTROLS_CONTEXT_KEY, { ask, enabled: () => true }]]),
            props: { groups: [createGroup(['Checkout failed', 'Payment timed out'])], open: true }
        });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Look Further' }));

        // Assert
        expect(ask).toHaveBeenCalledExactlyOnceWith(findDuplicatesPrompt);
        await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
        expect(mocks.merge).not.toHaveBeenCalled();
    });

    it('merges without a rule for new messages when that is unchecked', async () => {
        // Arrange
        render(DuplicateStacksDialog, {
            groups: [createGroup(['User anna signed in from web', 'User bob signed in from web'])],
            open: true,
            showProject: true
        });
        const text = screen.getByRole('dialog').textContent;
        await fireEvent.click(screen.getByRole('checkbox', { name: 'Also group every new message like User * signed in from web' }));

        // Act
        await fireEvent.click(screen.getByRole('button', { name: /^Merge 2/ }));

        // Assert
        expect(text).toContain('Acme Web');
        await waitFor(() => expect(mocks.merge).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ message_pattern: undefined })));
    });

    it('keeps a merged group in its place with an Undo, and brings it back', async () => {
        // Arrange
        const first = createGroup(['Checkout failed', 'Payment timed out']);
        const second = createGroup(['Import failed', 'Import stopped']);
        second.stack.id = '507f1f77bcf86cd799439020';
        second.duplicates[0]!.id = '507f1f77bcf86cd799439021';
        const { rerender } = render(DuplicateStacksDialog, { groups: [first, second], open: true });
        await fireEvent.click(screen.getByRole('button', { name: 'Merge 2: Checkout failed' }));
        const undo = await screen.findByRole('button', { name: 'Undo: Checkout failed' });
        await rerender({ groups: [second] });
        const mergedItem = undo.closest('li')!;
        const isStillFirst = mergedItem.previousElementSibling === null && mergedItem.textContent.includes('Merged 2 stacks into');
        const hadFocus = document.activeElement === undo;

        // Act
        await fireEvent.click(undo);

        // Assert
        expect(isStillFirst).toBe(true);
        expect(hadFocus).toBe(true);
        expect(await screen.findByRole('button', { name: 'Merge 2: Checkout failed' })).toHaveFocus();
        expect(mocks.separate).toHaveBeenCalledExactlyOnceWith({ id: '507f1f77bcf86cd799439010', stackId: '507f1f77bcf86cd799439011' });
        // Undoing a click doesn't say that the stacks are different.
        expect(mocks.suggestAgain).toHaveBeenCalledExactlyOnceWith({ id: '507f1f77bcf86cd799439010', stackIds: ['507f1f77bcf86cd799439011'] });
    });

    it('stops suggesting any two of the stacks someone says are different, until they take it back', async () => {
        // Arrange
        const group = createGroup(['Checkout failed', 'Payment timed out']);
        group.duplicates.push({ ...group.duplicates[0]!, id: '507f1f77bcf86cd799439012' });
        render(DuplicateStacksDialog, { groups: [group], open: true });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: /^All different/ }));
        await fireEvent.click(await screen.findByRole('button', { name: /^Undo/ }));

        // Assert
        await waitFor(() => expect(screen.getByRole('button', { name: /^All different/ })).toBeTruthy());
        const pairs = [
            [{ id: '507f1f77bcf86cd799439010', stackIds: ['507f1f77bcf86cd799439011', '507f1f77bcf86cd799439012'] }],
            [{ id: '507f1f77bcf86cd799439011', stackIds: ['507f1f77bcf86cd799439012'] }]
        ];
        expect(mocks.notDuplicates.mock.calls).toEqual(pairs);
        expect(mocks.suggestAgain.mock.calls).toEqual(pairs);
        expect(mocks.merge).not.toHaveBeenCalled();
    });

    it('leaves one stack out of a bigger group', async () => {
        // Arrange
        const group = createGroup(['Checkout failed', 'Payment timed out']);
        group.duplicates.push({ ...group.duplicates[0]!, id: '507f1f77bcf86cd799439012', title: 'Invoice failed' });
        render(DuplicateStacksDialog, { groups: [group], open: true });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Different: Invoice failed' }));

        // Assert
        await waitFor(() => expect(toast.success).toHaveBeenCalled());
        expect(mocks.notDuplicates.mock.calls).toEqual([[{ id: '507f1f77bcf86cd799439010', stackIds: ['507f1f77bcf86cd799439012'] }]]);
        expect(screen.getByRole('button', { name: /^Merge 3/ })).toHaveFocus();
    });
});
