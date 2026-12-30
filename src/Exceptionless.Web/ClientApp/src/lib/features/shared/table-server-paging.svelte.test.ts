import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, describe, expect, it } from 'vitest';

import TableServerPagingTestHarness from './table-server-paging.test-harness.svelte';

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
        { action: 'Next page', expected: { after: 'next-cursor', limit: 2, page: 4 }, reason: 'uses the next cursor when going forward' },
        { action: 'Previous page', expected: { before: 'previous-cursor', limit: 2, page: 2 }, reason: 'uses the previous cursor when going back' },
        { action: 'Show 10 rows', expected: { limit: 10 }, reason: 'drops the cursor when the page size changes' }
    ])('$reason', async ({ action, expected }) => {
        // Arrange
        render(TableServerPagingTestHarness, { paginationStrategy: 'cursor', parameters: { after: 'cursor-1', limit: 2, page: 3 } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: action }));

        // Assert
        expect(JSON.parse(screen.getByLabelText('Query parameters').textContent ?? '')).toEqual(expected);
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
