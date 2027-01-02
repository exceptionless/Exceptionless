import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const mocks = vi.hoisted(() => ({ merge: vi.fn(), notDuplicates: vi.fn(), separate: vi.fn() }));
const toast = vi.hoisted(() => ({ error: vi.fn(), success: vi.fn() }));

vi.mock('svelte-sonner', () => ({ toast }));
vi.mock('../../api.svelte', () => ({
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

        // Act
        await fireEvent.click(screen.getByRole('button', { name: /^Merge 2/ }));

        // Assert
        expect(screen.getByText('Same message')).toBeTruthy();
        expect(screen.queryByText('Acme Web')).toBeNull();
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
        await fireEvent.click(screen.getByRole('checkbox', { name: 'Also group every new message like User * signed in from web' }));

        // Act
        await fireEvent.click(screen.getByRole('button', { name: /^Merge 2/ }));

        // Assert
        expect(screen.getByText('Acme Web')).toBeTruthy();
        await waitFor(() => expect(mocks.merge).toHaveBeenCalledExactlyOnceWith(expect.objectContaining({ message_pattern: undefined })));
    });

    it('separates the stacks again when the merge is undone', async () => {
        // Arrange
        render(DuplicateStacksDialog, { groups: [createGroup(['Checkout failed', 'Payment timed out'])], open: true });
        await fireEvent.click(screen.getByRole('button', { name: /^Merge 2/ }));
        await waitFor(() => expect(toast.success).toHaveBeenCalledOnce());

        // Act
        toast.success.mock.calls[0]![1].action.onClick();

        // Assert
        await waitFor(() => expect(mocks.separate).toHaveBeenCalledExactlyOnceWith({ id: '507f1f77bcf86cd799439010', stackId: '507f1f77bcf86cd799439011' }));
    });

    it('stops suggesting any two of the stacks someone says are different', async () => {
        // Arrange
        const group = createGroup(['Checkout failed', 'Payment timed out']);
        group.duplicates.push({ ...group.duplicates[0]!, id: '507f1f77bcf86cd799439012' });
        render(DuplicateStacksDialog, { groups: [group], open: true });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: /^Different/ }));

        // Assert
        await waitFor(() => expect(toast.success).toHaveBeenCalledOnce());
        expect(mocks.notDuplicates.mock.calls).toEqual([
            [{ id: '507f1f77bcf86cd799439010', stackIds: ['507f1f77bcf86cd799439011', '507f1f77bcf86cd799439012'] }],
            [{ id: '507f1f77bcf86cd799439011', stackIds: ['507f1f77bcf86cd799439012'] }]
        ]);
        expect(mocks.merge).not.toHaveBeenCalled();
    });
});
