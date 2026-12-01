import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const toast = vi.hoisted(() => ({ error: vi.fn(), success: vi.fn() }));
const startBulkOperation = vi.hoisted(() => vi.fn());
const postBulkOperation = vi.hoisted(() => vi.fn(() => ({ mutateAsync: startBulkOperation })));

vi.mock('#features/organizations/context.svelte.ts', () => ({ organization: { current: 'current-organization-id' } }));
vi.mock('#features/tasks/api.svelte.ts', () => ({ postBulkOperation }));
vi.mock('svelte-sonner', () => ({ toast }));

import EventsBulkActionsDropdownMenu from './events-bulk-actions-dropdown-menu.svelte';

describe('EventsBulkActionsDropdownMenu', () => {
    beforeEach(() => {
        startBulkOperation.mockReset();
        startBulkOperation.mockResolvedValue(undefined);
        toast.success.mockClear();
        toast.error.mockClear();
    });

    afterEach(async () => {
        cleanup();
        // Bits UI defers body-scroll restoration by 24 ms after an overlay unmounts.
        await new Promise((resolve) => window.setTimeout(resolve, 30));
    });

    it('requires a selected event before opening bulk actions', async () => {
        const table = {
            getSelectedRowModel: () => ({ flatRows: [] }),
            resetRowSelection: vi.fn()
        } as never;
        render(EventsBulkActionsDropdownMenu, { props: { table } });

        const trigger = screen.getByRole('button', { name: 'Actions' }) as HTMLButtonElement;
        expect(trigger.disabled).toBe(false);
        expect(trigger.getAttribute('aria-disabled')).toBe('true');
        expect(trigger.title).toBe('Select one or more events to use bulk actions');
        expect(document.getElementById(trigger.getAttribute('aria-describedby')!)?.textContent).toBe('Select one or more events to use bulk actions.');
        trigger.focus();
        expect(document.activeElement).toBe(trigger);
        await fireEvent.click(trigger);
        expect(screen.queryByRole('menuitem', { name: /^Delete/ })).toBeNull();
    });

    it('does not repeat the trigger label inside the menu', async () => {
        const table = {
            getSelectedRowModel: () => ({ flatRows: [{ id: 'event-id' }] }),
            resetRowSelection: vi.fn()
        } as never;
        render(EventsBulkActionsDropdownMenu, { props: { table } });

        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));

        expect([...document.querySelectorAll('[data-slot="dropdown-menu-group-heading"]')].map((heading) => heading.textContent?.trim())).not.toContain(
            'Actions'
        );
        expect(screen.getByRole('menuitem', { name: /^Delete/ })).toBeTruthy();
    });

    it('deletes the selected events and clears the selection', async () => {
        // Arrange
        const resetRowSelection = vi.fn();
        const table = {
            getSelectedRowModel: () => ({ flatRows: [{ id: 'event-id' }] }),
            resetRowSelection
        } as never;
        render(EventsBulkActionsDropdownMenu, { props: { table } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: /^Delete/ }));
        await fireEvent.click(screen.getByRole('button', { name: 'Delete Event' }));

        // Assert
        await waitFor(() => expect(startBulkOperation).toHaveBeenCalledOnce());
        expect(startBulkOperation).toHaveBeenCalledWith({
            organization_id: 'current-organization-id',
            selection: { ids: ['event-id'], kind: 'Ids' },
            type: 'events.delete'
        });
        expect(resetRowSelection).toHaveBeenCalledOnce();
        expect(toast.success).not.toHaveBeenCalled();
    });

    it('uses the selected count for the bulk delete confirmation', async () => {
        // Arrange
        const table = {
            getSelectedRowModel: () => ({ flatRows: [{ id: 'event-id-1' }, { id: 'event-id-2' }] }),
            resetRowSelection: vi.fn()
        } as never;
        render(EventsBulkActionsDropdownMenu, { props: { table } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: /^Delete/ }));
        await fireEvent.click(screen.getByRole('button', { name: 'Delete 2 Events' }));

        // Assert
        await waitFor(() => expect(startBulkOperation).toHaveBeenCalledOnce());
        expect(toast.success).not.toHaveBeenCalled();
    });

    it('closes the confirmation when selected row IDs change even if the count stays the same', async () => {
        // Arrange
        const firstTable = { getSelectedRowModel: () => ({ flatRows: [{ id: 'event-a' }] }), resetRowSelection: vi.fn() } as never;
        const nextTable = { getSelectedRowModel: () => ({ flatRows: [{ id: 'event-b' }] }), resetRowSelection: vi.fn() } as never;
        const { rerender } = render(EventsBulkActionsDropdownMenu, { props: { table: firstTable } });
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: /^Delete/ }));
        expect(screen.getByRole('alertdialog')).toBeTruthy();

        // Act
        await rerender({ table: nextTable });

        // Assert
        await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
        expect(startBulkOperation).not.toHaveBeenCalled();
    });

    const threeEventsInTwoStacks = () =>
        ({
            getSelectedRowModel: () => ({
                flatRows: [
                    { id: 'event-1', original: { stack_id: 'stack-a' } },
                    { id: 'event-2', original: { stack_id: 'stack-a' } },
                    { id: 'event-3', original: { stack_id: 'stack-b' } }
                ]
            }),
            resetRowSelection: vi.fn()
        }) as never;

    it('asks before a stack action and says it changes every event in the stacks', async () => {
        // Arrange
        render(EventsBulkActionsDropdownMenu, { props: { table: threeEventsInTwoStacks() } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: 'Mark Ignored' }));

        // Assert
        expect((screen.getByRole('alertdialog').textContent ?? '').replace(/\s+/g, ' ')).toContain(
            'This changes the 2 stacks of the 3 selected events, so it applies to every event in those stacks, not only the ones you selected.'
        );
        expect(startBulkOperation).not.toHaveBeenCalled();
    });

    it('changes the status of the distinct stacks of the selected events once confirmed', async () => {
        // Arrange
        const table = threeEventsInTwoStacks() as unknown as { resetRowSelection: () => void };
        render(EventsBulkActionsDropdownMenu, { props: { table: table as never } });
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: 'Mark Ignored' }));

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Mark 2 Stacks Ignored' }));

        // Assert
        await waitFor(() => expect(startBulkOperation).toHaveBeenCalledOnce());
        expect(startBulkOperation).toHaveBeenCalledWith({
            organization_id: 'current-organization-id',
            parameters: { status: 'ignored' },
            selection: { ids: ['stack-a', 'stack-b'], kind: 'Ids' },
            type: 'stacks.change-status'
        });
        expect(table.resetRowSelection).toHaveBeenCalledOnce();
    });

    it('says that marking critical changes only future events', async () => {
        // Arrange
        const table = {
            getSelectedRowModel: () => ({ flatRows: [{ id: 'event-1', original: { stack_id: 'stack-a' } }] }),
            resetRowSelection: vi.fn()
        } as never;
        render(EventsBulkActionsDropdownMenu, { props: { table } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: 'Mark Critical' }));

        // Assert
        const dialogText = (screen.getByRole('alertdialog').textContent ?? '').replace(/\s+/g, ' ');
        expect(dialogText).toContain("so it applies to all future events in that stack. Existing events, including the selected ones, don't change.");
        expect(dialogText).not.toContain('every event in that stack');
    });

    it('marks the stacks of the selected events critical once confirmed', async () => {
        // Arrange
        const table = {
            getSelectedRowModel: () => ({ flatRows: [{ id: 'event-1', original: { stack_id: 'stack-a' } }] }),
            resetRowSelection: vi.fn()
        } as never;
        render(EventsBulkActionsDropdownMenu, { props: { table } });
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
        await fireEvent.click(screen.getByRole('menuitem', { name: 'Mark Critical' }));

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Mark Stack Critical' }));

        // Assert
        await waitFor(() => expect(startBulkOperation).toHaveBeenCalledOnce());
        expect(startBulkOperation).toHaveBeenCalledWith(
            expect.objectContaining({ parameters: { critical: 'true' }, selection: { ids: ['stack-a'], kind: 'Ids' }, type: 'stacks.mark-critical' })
        );
    });

    it('offers no stack actions to delete stacks', async () => {
        // Arrange
        const table = {
            getSelectedRowModel: () => ({ flatRows: [{ id: 'event-1', original: { stack_id: 'stack-a' } }] }),
            resetRowSelection: vi.fn()
        } as never;
        render(EventsBulkActionsDropdownMenu, { props: { table } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));

        // Assert
        expect(screen.getAllByRole('menuitem', { name: /^Delete/ })).toHaveLength(1);
        expect((document.querySelector('[data-slot="stack-actions-scope"]')?.textContent ?? '').replace(/\s+/g, ' ').trim()).toBe(
            'Applies to 1 stack and all its events'
        );
        expect(screen.getByRole('menuitem', { name: 'Mark Open' })).toBeTruthy();
    });

    describe('when everything matching the filter is selected', () => {
        const allMatching = { count: 1234, filter: 'type:error', offset: '-300m', organizationId: 'organization-id', time: '[now-7d TO now]' };

        it('enables the menu without selected rows and confirms an estimated count', async () => {
            // Arrange
            const table = { getSelectedRowModel: () => ({ flatRows: [] }), resetRowSelection: vi.fn() } as never;
            render(EventsBulkActionsDropdownMenu, { props: { allMatching, table } });

            // Act
            const trigger = screen.getByRole('button', { name: 'Actions' });
            await fireEvent.click(trigger);
            await fireEvent.click(screen.getByRole('menuitem', { name: /^Delete/ }));

            // Assert
            expect(trigger.getAttribute('aria-disabled')).toBe('false');
            expect(screen.getByRole('heading', { name: 'Delete Matching Events' })).toBeTruthy();
            expect(screen.getByText(/~\s*1,234\s+events match this filter\. The final count may differ\. This can't be undone\./)).toBeTruthy();
            expect(screen.getByRole('button', { name: 'Delete Matching Events' })).toBeTruthy();
        });

        it('deletes against the filter instead of the selected rows', async () => {
            // Arrange
            const resetRowSelection = vi.fn();
            const onAllMatchingStarted = vi.fn();
            const table = { getSelectedRowModel: () => ({ flatRows: [{ id: 'event-id' }] }), resetRowSelection } as never;
            render(EventsBulkActionsDropdownMenu, { props: { allMatching, onAllMatchingStarted, table } });

            // Act
            await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
            await fireEvent.click(screen.getByRole('menuitem', { name: /^Delete/ }));
            await fireEvent.click(screen.getByRole('button', { name: 'Delete Matching Events' }));

            // Assert
            await waitFor(() => expect(startBulkOperation).toHaveBeenCalledOnce());
            expect(startBulkOperation).toHaveBeenCalledWith({
                organization_id: 'organization-id',
                selection: { filter: 'type:error', kind: 'Filter', offset: '-300m', time: '[now-7d TO now]' },
                type: 'events.delete'
            });
            expect(resetRowSelection).toHaveBeenCalledOnce();
            expect(onAllMatchingStarted).toHaveBeenCalledOnce();
            expect(toast.success).not.toHaveBeenCalled();
        });

        it('runs stack actions against the filter and confirms the matching stack count', async () => {
            // Arrange
            const onAllMatchingStarted = vi.fn();
            const table = { getSelectedRowModel: () => ({ flatRows: [] }), resetRowSelection: vi.fn() } as never;
            render(EventsBulkActionsDropdownMenu, { props: { allMatching, allMatchingStackCount: 62, onAllMatchingStarted, table } });

            // Act
            await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
            await fireEvent.click(screen.getByRole('menuitem', { name: 'Mark Ignored' }));
            const dialogText = (screen.getByRole('alertdialog').textContent ?? '').replace(/\s+/g, ' ');
            await fireEvent.click(screen.getByRole('button', { name: 'Mark Matching Stacks Ignored' }));

            // Assert
            expect(dialogText).toContain('62 stacks match this filter.');
            expect(dialogText).toContain('applies to all events in those stacks, including events outside this filter.');
            await waitFor(() => expect(startBulkOperation).toHaveBeenCalledOnce());
            expect(startBulkOperation).toHaveBeenCalledWith({
                organization_id: 'organization-id',
                parameters: { status: 'ignored' },
                selection: { filter: 'type:error', kind: 'Filter', offset: '-300m', time: '[now-7d TO now]' },
                type: 'stacks.change-status'
            });
            expect(onAllMatchingStarted).toHaveBeenCalledOnce();
        });

        it('offers stack actions before the stack count is known', async () => {
            // Arrange
            const table = { getSelectedRowModel: () => ({ flatRows: [] }), resetRowSelection: vi.fn() } as never;
            render(EventsBulkActionsDropdownMenu, { props: { allMatching, allMatchingStackCount: undefined, table } });

            // Act
            await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
            await fireEvent.click(screen.getByRole('menuitem', { name: 'Mark Ignored' }));

            // Assert
            const dialogText = (screen.getByRole('alertdialog').textContent ?? '').replace(/\s+/g, ' ');
            expect(dialogText).not.toMatch(/\d+ stacks? match/);
            expect(screen.getByRole('button', { name: 'Mark Matching Stacks Ignored' })).toBeTruthy();
        });

        it('sends one request when the confirmation is clicked again while the first is pending', async () => {
            // Arrange
            let finishRequest!: () => void;
            startBulkOperation.mockReturnValue(new Promise<void>((resolve) => (finishRequest = resolve)));
            const table = { getSelectedRowModel: () => ({ flatRows: [] }), resetRowSelection: vi.fn() } as never;
            render(EventsBulkActionsDropdownMenu, { props: { allMatching, table } });
            await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
            await fireEvent.click(screen.getByRole('menuitem', { name: /^Delete/ }));
            const confirm = screen.getByRole('button', { name: 'Delete Matching Events' }) as HTMLButtonElement;

            // Act
            await fireEvent.click(confirm);
            await fireEvent.click(confirm);
            confirm.click();

            // Assert
            expect(startBulkOperation).toHaveBeenCalledOnce();
            expect(confirm.disabled).toBe(true);
            finishRequest();
            await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
            expect(startBulkOperation).toHaveBeenCalledOnce();
        });

        it('keeps the selection when starting the operation fails', async () => {
            // Arrange
            startBulkOperation.mockRejectedValue({ title: 'Another destructive operation is already running for this project.' });
            const resetRowSelection = vi.fn();
            const onAllMatchingStarted = vi.fn();
            const table = { getSelectedRowModel: () => ({ flatRows: [] }), resetRowSelection } as never;
            render(EventsBulkActionsDropdownMenu, { props: { allMatching, onAllMatchingStarted, table } });

            // Act
            await fireEvent.click(screen.getByRole('button', { name: 'Actions' }));
            await fireEvent.click(screen.getByRole('menuitem', { name: /^Delete/ }));
            await fireEvent.click(screen.getByRole('button', { name: 'Delete Matching Events' }));

            // Assert
            await waitFor(() => expect(startBulkOperation).toHaveBeenCalledOnce());
            expect(resetRowSelection).not.toHaveBeenCalled();
            expect(onAllMatchingStarted).not.toHaveBeenCalled();
            expect(toast.success).not.toHaveBeenCalled();
            expect(toast.error).toHaveBeenCalledWith('Another destructive operation is already running for this project.');
        });
    });
});
