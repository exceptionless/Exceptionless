import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, describe, expect, it } from 'vitest';

import TableMemoryPagingTestHarness from './table-memory-paging.test-harness.svelte';

afterEach(cleanup);

describe('shared table memory paging', () => {
    it('shows the rows of the page the user goes to', async () => {
        // Arrange
        render(TableMemoryPagingTestHarness, { rows: createRows(12) });

        // Act
        await goTo('next');
        await goTo('next');

        // Assert
        expect(screen.getByLabelText('Page 3 of 3')).toBeTruthy();
        expect(getVisibleRows()).toBe('11,12');
    });

    it('returns to the rows of the first page', async () => {
        // Arrange
        render(TableMemoryPagingTestHarness, { rows: createRows(12) });
        await goTo('next');
        await goTo('next');

        // Act
        await goTo('first');

        // Assert
        expect(screen.getByLabelText('Page 1 of 3')).toBeTruthy();
        expect(getVisibleRows()).toBe('1,2,3,4,5');
    });

    it('shows the last page when the current page no longer exists', async () => {
        // Arrange
        const { rerender } = render(TableMemoryPagingTestHarness, { rows: createRows(12) });
        await goTo('next');
        await goTo('next');

        // Act
        await rerender({ rows: createRows(7) });

        // Assert
        expect(screen.getByLabelText('Page 2 of 2')).toBeTruthy();
        expect(getVisibleRows()).toBe('6,7');
    });

    it('opens on the requested page when the rows load later', async () => {
        // Arrange
        const { rerender } = render(TableMemoryPagingTestHarness, { page: 2, rows: [] });

        // Act
        await rerender({ rows: createRows(12) });

        // Assert
        expect(screen.getByLabelText('Page 2 of 3')).toBeTruthy();
        expect(getVisibleRows()).toBe('6,7,8,9,10');
    });

    it('sorts the rows', async () => {
        // Arrange
        render(TableMemoryPagingTestHarness, { rows: createRows(4) });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Sort descending' }));

        // Assert
        expect(getVisibleRows()).toBe('4,3,2,1');
    });

    it('sorts every row and returns to the first page', async () => {
        // Arrange
        render(TableMemoryPagingTestHarness, { rows: createRows(12) });
        await goTo('next');

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Sort descending' }));

        // Assert
        expect(screen.getByLabelText('Page 1 of 3')).toBeTruthy();
        expect(getVisibleRows()).toBe('12,11,10,9,8');
    });

    it('returns to the first page with more rows when the page size grows', async () => {
        // Arrange
        render(TableMemoryPagingTestHarness, { rows: createRows(12) });
        await goTo('next');

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Show 10 rows' }));

        // Assert
        expect(screen.getByLabelText('Page 1 of 2')).toBeTruthy();
        expect(getVisibleRows()).toBe('1,2,3,4,5,6,7,8,9,10');
    });
});

function createRows(count: number) {
    return Array.from({ length: count }, (_, index) => ({ id: String(index + 1) }));
}

function getVisibleRows(): string | undefined {
    return screen.getByLabelText('Visible rows').textContent?.trim();
}

async function goTo(page: 'first' | 'next'): Promise<void> {
    await fireEvent.click(screen.getByRole('button', { name: `Go to ${page} page` }));
}
