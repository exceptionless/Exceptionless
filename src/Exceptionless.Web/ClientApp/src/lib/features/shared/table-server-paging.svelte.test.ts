import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, describe, expect, it } from 'vitest';

import TableServerPagingTestHarness from './table-server-paging.test-harness.svelte';

const cursorPage = { after: 'cursor-1', limit: 2, page: 3, sort: '-id' };
const offsetPage = { limit: 2, page: 3, sort: '-id' };

afterEach(cleanup);

describe('shared table server paging', () => {
    it.each([
        {
            expected: { limit: 2, page: 1, sort: '-id' },
            paginationStrategy: 'offset' as const,
            parameters: { limit: 2, page: 3, sort: 'id' },
            reason: 'requests the first sorted page with offset paging'
        },
        {
            expected: { limit: 2, page: 1 },
            paginationStrategy: 'offset' as const,
            parameters: { limit: 2, page: 3 },
            reason: 'does not add a sort parameter with offset paging'
        },
        {
            expected: { limit: 2, sort: '-id' },
            paginationStrategy: 'cursor' as const,
            parameters: { after: 'cursor-1', limit: 2, sort: 'id' },
            reason: 'drops the cursor and requests the sort with cursor paging'
        },
        {
            expected: { limit: 2 },
            paginationStrategy: 'cursor' as const,
            parameters: { before: 'cursor-1', limit: 2 },
            reason: 'does not add a sort parameter with cursor paging'
        }
    ])('$reason when the sort changes', async ({ expected, paginationStrategy, parameters }) => {
        // Arrange
        render(TableServerPagingTestHarness, { paginationStrategy, parameters });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Sort descending' }));

        // Assert
        expect(JSON.parse(screen.getByLabelText('Query parameters').textContent ?? '')).toEqual(expected);
        expect(getVisibleRows()).toBe('row-1,row-2');
    });

    it.each([
        {
            action: 'Next page',
            expected: { after: 'next-cursor', limit: 2, page: 4, sort: '-id' },
            paginationStrategy: 'cursor' as const,
            parameters: cursorPage,
            reason: 'uses the next cursor when going forward'
        },
        {
            action: 'Previous page',
            expected: { before: 'previous-cursor', limit: 2, page: 2, sort: '-id' },
            paginationStrategy: 'cursor' as const,
            parameters: cursorPage,
            reason: 'uses the previous cursor when going back'
        },
        {
            action: 'Show 10 rows',
            expected: { limit: 10, sort: '-id' },
            paginationStrategy: 'cursor' as const,
            parameters: cursorPage,
            reason: 'drops the cursor when the page size changes'
        },
        {
            action: 'Next page',
            expected: { after: 'next-cursor', limit: 2, page: 4, sort: '-id' },
            manualSorting: false,
            paginationStrategy: 'cursor' as const,
            parameters: cursorPage,
            reason: 'goes forward in the event stream'
        },
        {
            action: 'Previous page',
            expected: { before: 'previous-cursor', limit: 2, page: 2, sort: '-id' },
            manualSorting: false,
            paginationStrategy: 'cursor' as const,
            parameters: cursorPage,
            reason: 'goes back in the event stream'
        },
        {
            action: 'Next page',
            expected: { limit: 2, page: 4, sort: '-id' },
            paginationStrategy: 'offset' as const,
            parameters: offsetPage,
            reason: 'requests the next page with offset paging'
        },
        {
            action: 'Previous page',
            expected: { limit: 2, page: 2, sort: '-id' },
            paginationStrategy: 'offset' as const,
            parameters: offsetPage,
            reason: 'requests the previous page with offset paging'
        }
    ])('$reason and shows every returned row in the order of the server', async ({ action, expected, manualSorting, paginationStrategy, parameters }) => {
        // Arrange
        render(TableServerPagingTestHarness, { manualSorting, paginationStrategy, parameters });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: action }));

        // Assert
        expect(JSON.parse(screen.getByLabelText('Query parameters').textContent ?? '')).toEqual(expected);
        expect(getVisibleRows()).toBe('row-1,row-2');
    });

    it('removes a row from the current page', async () => {
        // Arrange
        render(TableServerPagingTestHarness, { paginationStrategy: 'offset', parameters: { limit: 2, page: 1 } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Remove first row' }));

        // Assert
        expect(getVisibleRows()).toBe('row-2');
    });
});

function getVisibleRows(): string | undefined {
    return screen.getByLabelText('Visible rows').textContent?.trim();
}
