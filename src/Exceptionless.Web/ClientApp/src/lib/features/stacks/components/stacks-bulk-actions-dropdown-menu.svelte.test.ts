import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const mergeStacks = vi.hoisted(() => vi.fn());
const startBulk = vi.hoisted(() => vi.fn());
const toast = vi.hoisted(() => ({ error: vi.fn(), success: vi.fn() }));

vi.mock('svelte-sonner', () => ({ toast }));
vi.mock('#features/tasks/api.svelte.ts', () => ({ postBulkOperation: () => ({ mutateAsync: startBulk }) }));
vi.mock('../api.svelte', () => ({
    deleteNotDuplicates: () => ({ isPending: false, mutateAsync: vi.fn() }),
    postMarkNotDuplicates: () => ({ isPending: false, mutateAsync: vi.fn() }),
    postMergeStacks: () => ({ isPending: false, mutateAsync: mergeStacks }),
    postSeparateStack: () => ({ isPending: false, mutateAsync: vi.fn() })
}));
vi.mock('#features/organizations/context.svelte.ts', () => ({ organization: { current: 'current-organization-id' } }));

import { BulkOperationSelectionKind } from '#features/tasks/models.ts';

import StacksBulkActionsDropdownMenu from './stacks-bulk-actions-dropdown-menu.svelte';

const allMatching = { count: 1234, filter: 'status:open', offset: '60m', organizationId: 'organization-id', time: '[now-7d TO now]' };
const selection = { filter: 'status:open', kind: BulkOperationSelectionKind.Filter, offset: '60m', time: '[now-7d TO now]' };

async function choose(item: string) {
    await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
    await fireEvent.click(screen.getByRole('menuitem', { name: item }));
}

function createStackRow(id: string, title: string, total: number, projectId = 'project-id') {
    return {
        first_occurrence: '2026-01-01T00:00:00Z',
        id,
        last_occurrence: '2026-01-02T00:00:00Z',
        project_id: projectId,
        status: 'open',
        title,
        total_occurrences: total,
        type: 'log'
    };
}

function renderMatching(onAllMatchingStarted = vi.fn()) {
    const resetRowSelection = vi.fn();
    const table = { getSelectedRowModel: () => ({ flatRows: [{ id: 'a' }] }), resetRowSelection } as never;
    render(StacksBulkActionsDropdownMenu, { props: { allMatching, onAllMatchingStarted, table } });
    return { onAllMatchingStarted, resetRowSelection };
}

function renderStacks(rows: ReturnType<typeof createStackRow>[]) {
    const resetRowSelection = vi.fn();
    const table = { getSelectedRowModel: () => ({ flatRows: rows.map((original) => ({ id: original.id, original })) }), resetRowSelection } as never;
    render(StacksBulkActionsDropdownMenu, { props: { getStack: (row: unknown) => row as never, table } });
    return { resetRowSelection };
}

describe('StacksBulkActionsDropdownMenu', () => {
    beforeEach(() => {
        mergeStacks.mockReset();
        mergeStacks.mockResolvedValue({});
        startBulk.mockReset();
        startBulk.mockResolvedValue(undefined);
        toast.error.mockClear();
        toast.success.mockClear();
    });

    afterEach(async () => {
        cleanup();
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    it('requires a selected stack before opening bulk actions', async () => {
        const table = {
            getSelectedRowModel: () => ({ flatRows: [] }),
            resetRowSelection: vi.fn()
        } as never;

        render(StacksBulkActionsDropdownMenu, { props: { table } });

        const trigger = screen.getByRole('button', { name: 'Actions' }) as HTMLButtonElement;
        expect(trigger.disabled).toBe(false);
        expect(trigger.getAttribute('aria-disabled')).toBe('true');
        expect(trigger.title).toBe('Select one or more stacks to use bulk actions');
        expect(document.getElementById(trigger.getAttribute('aria-describedby')!)?.textContent).toBe('Select one or more stacks to use bulk actions.');
        trigger.focus();
        expect(document.activeElement).toBe(trigger);
        await fireEvent.click(trigger);
        expect(screen.queryByRole('menuitem', { name: 'Open' })).toBeNull();
    });

    it('enables bulk actions when a stack is selected', () => {
        const table = {
            getSelectedRowModel: () => ({ flatRows: [{ id: 'stack-id' }] }),
            resetRowSelection: vi.fn()
        } as never;

        render(StacksBulkActionsDropdownMenu, { props: { table } });

        const trigger = screen.getByRole('button', { name: 'Actions' }) as HTMLButtonElement;
        expect(trigger.disabled).toBe(false);
        expect(trigger.title).toBe('Actions');
    });

    it('starts a background task for the selected stack ids without confirming', async () => {
        // Arrange
        const ids = Array.from({ length: 12 }, (_, index) => `stack-${index}`);
        const resetRowSelection = vi.fn();
        const onAllMatchingStarted = vi.fn();
        const table = { getSelectedRowModel: () => ({ flatRows: ids.map((id) => ({ id })) }), resetRowSelection } as never;
        render(StacksBulkActionsDropdownMenu, { props: { onAllMatchingStarted, table } });

        // Act
        await choose('Ignored');

        // Assert
        await waitFor(() =>
            expect(startBulk).toHaveBeenCalledWith({
                organization_id: 'current-organization-id',
                parameters: { status: 'ignored' },
                selection: { ids, kind: BulkOperationSelectionKind.Ids },
                type: 'stacks.change-status'
            })
        );
        expect(screen.queryByRole('alertdialog')).toBeNull();
        expect(resetRowSelection).toHaveBeenCalledOnce();
        expect(onAllMatchingStarted).not.toHaveBeenCalled();
        expect(toast.success).not.toHaveBeenCalled();
    });

    it.each([
        ['Open', 'Mark Matching Stacks Open', 'stacks.change-status', { status: 'open' }],
        ['Ignored', 'Mark Matching Stacks Ignored', 'stacks.change-status', { status: 'ignored' }]
    ])('confirms the estimated count and then starts %s on everything matching', async (item, button, type, parameters) => {
        // Arrange
        const { onAllMatchingStarted, resetRowSelection } = renderMatching();

        // Act
        await choose(item);
        const dialogText = screen.getByRole('alertdialog').textContent?.replace(/\s+/g, ' ');
        await fireEvent.click(screen.getByRole('button', { name: button }));

        // Assert
        expect(dialogText).toContain('~1,234 stacks match this filter. The final count may differ.');
        await waitFor(() => expect(startBulk).toHaveBeenCalledWith({ organization_id: 'organization-id', parameters, selection, type }));
        expect(onAllMatchingStarted).toHaveBeenCalledOnce();
        expect(resetRowSelection).toHaveBeenCalledOnce();
    });

    it('only opens the snooze durations when the submenu is opened with the keyboard', async () => {
        // Arrange
        renderMatching();
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        const trigger = screen.getByRole('menuitem', { name: 'Snoozed' });
        trigger.focus();

        // Act
        await fireEvent.keyDown(trigger, { key: 'ArrowRight' });

        // Assert
        expect(await screen.findByRole('menuitem', { name: '6 Hours' })).toBeTruthy();
        expect(screen.queryByRole('alertdialog')).toBeNull();
        expect(startBulk).not.toHaveBeenCalled();
    });

    it('confirms the chosen snooze duration and its end time before snoozing everything matching', async () => {
        // Arrange
        renderMatching();
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        const trigger = screen.getByRole('menuitem', { name: 'Snoozed' });
        trigger.focus();
        await fireEvent.keyDown(trigger, { key: 'ArrowRight' });

        // Act
        await fireEvent.click(await screen.findByRole('menuitem', { name: '6 Hours' }));
        const dialogText = screen.getByRole('alertdialog').textContent?.replace(/\s+/g, ' ');
        await fireEvent.click(screen.getByRole('button', { name: 'Snooze Matching Stacks' }));

        // Assert
        expect(dialogText).toContain('Snooze for 6 hours, until ');
        await waitFor(() => expect(startBulk).toHaveBeenCalledOnce());
        const request = startBulk.mock.calls[0]![0];
        expect(request.type).toBe('stacks.snooze');
        const hours = (new Date(request.parameters.snooze_until_utc).getTime() - Date.now()) / 3600000;
        expect(hours).toBeGreaterThan(5.9);
        expect(hours).toBeLessThan(6.1);
    });

    it('starts mark fixed with the optional version and deletes with no parameters', async () => {
        // Arrange
        renderMatching();

        // Act
        await choose('Fixed');
        await fireEvent.input(screen.getByLabelText('Version'), { target: { value: '1.2.3' } });
        await fireEvent.click(screen.getByRole('button', { name: 'Mark Matching Stacks Fixed' }));

        // Assert
        await waitFor(() =>
            expect(startBulk).toHaveBeenCalledWith({
                organization_id: 'organization-id',
                parameters: { version: '1.2.3' },
                selection,
                type: 'stacks.mark-fixed'
            })
        );
    });

    it('reports the problem and keeps the selection when the delete cannot start', async () => {
        // Arrange
        startBulk.mockRejectedValue({ status: 409, title: 'Another destructive operation is already running for this project.' });
        const { onAllMatchingStarted, resetRowSelection } = renderMatching();

        // Act
        await choose('Delete');
        await fireEvent.click(screen.getByRole('button', { name: 'Delete Matching Stacks' }));

        // Assert
        await waitFor(() =>
            expect(startBulk).toHaveBeenCalledWith({ organization_id: 'organization-id', parameters: undefined, selection, type: 'stacks.delete' })
        );
        await waitFor(() => expect(toast.error).toHaveBeenCalled());
        expect(onAllMatchingStarted).not.toHaveBeenCalled();
        expect(resetRowSelection).not.toHaveBeenCalled();
    });

    it('discards everything matching', async () => {
        // Arrange
        renderMatching();

        // Act
        await choose('Discarded');
        await fireEvent.click(screen.getByRole('button', { name: 'Discard Matching Stacks' }));

        // Assert
        await waitFor(() =>
            expect(startBulk).toHaveBeenCalledWith({
                organization_id: 'organization-id',
                parameters: { status: 'discarded' },
                selection,
                type: 'stacks.change-status'
            })
        );
    });

    it('merges the selected stacks into the one with the most events', async () => {
        // Arrange
        const { resetRowSelection } = renderStacks([createStackRow('small', 'Timeout in cart', 2), createStackRow('big', 'Checkout failed', 90)]);
        await choose('Merge');

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Merge 2 Stacks' }));

        // Assert
        await waitFor(() => expect(mergeStacks).toHaveBeenCalledExactlyOnceWith({ id: 'big', message_pattern: undefined, stack_ids: ['small'] }));
        await waitFor(() => expect(resetRowSelection).toHaveBeenCalledOnce());
        expect(startBulk).not.toHaveBeenCalled();
    });

    it('keeps the chosen stack and groups new messages like the merged ones', async () => {
        // Arrange
        renderStacks([createStackRow('first', 'User anna signed in from web', 9), createStackRow('second', 'User bob signed in from web', 3)]);
        await choose('Merge');
        await fireEvent.click(screen.getByRole('radio', { name: /User bob signed in/ }));

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Merge 2 Stacks' }));

        // Assert
        await waitFor(() =>
            expect(mergeStacks).toHaveBeenCalledExactlyOnceWith({ id: 'second', message_pattern: 'User * signed in from web', stack_ids: ['first'] })
        );
    });

    it.each([
        ['one stack', [createStackRow('a', 'A', 1)], 'Select two or more stacks'],
        ['stacks of two projects', [createStackRow('a', 'A', 1), createStackRow('b', 'B', 1, 'other-project-id')], 'Select stacks of one project'],
        ['stacks of two types', [createStackRow('a', 'A', 1), { ...createStackRow('b', 'B', 1), type: 'error' }], 'Select stacks of one type'],
        ['too many stacks', Array.from({ length: 52 }, (_, index) => createStackRow(`stack-${index}`, 'A', 1)), 'Select at most 51 stacks']
    ])('says why %s can not be merged', async (_, rows, reason) => {
        // Arrange
        renderStacks(rows);

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));

        // Assert
        const item = screen.getByRole('menuitem', { name: `Merge ${reason}` });
        expect(item.getAttribute('aria-disabled')).toBe('true');
    });
});
