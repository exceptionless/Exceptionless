import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, describe, expect, it } from 'vitest';

import TableMemoryPagingTestHarness from './table-memory-paging.test-harness.svelte';

afterEach(cleanup);

describe('shared table memory paging', () => {
    it('walks every page of rows and back to the first page', async () => {
        // Arrange
        render(TableMemoryPagingTestHarness, { rows: createRows(12) });
        expect(getPage()).toBe('Page 1 of 3');
        expect(getVisibleRows()).toBe('row-01,row-02,row-03,row-04,row-05');

        // Act
        await goTo('next');

        // Assert
        expect(getPage()).toBe('Page 2 of 3');
        expect(getVisibleRows()).toBe('row-06,row-07,row-08,row-09,row-10');
        expect(screen.getByLabelText('Page parameter').textContent).toBe('2');

        // Act
        await goTo('next');

        // Assert
        expect(getPage()).toBe('Page 3 of 3');
        expect(getVisibleRows()).toBe('row-11,row-12');
        expect(screen.getByRole('button', { name: 'Go to next page' }).getAttribute('aria-disabled')).toBe('true');

        // Act
        await goTo('first');

        // Assert
        expect(getPage()).toBe('Page 1 of 3');
        expect(getVisibleRows()).toBe('row-01,row-02,row-03,row-04,row-05');
        expect(screen.getByLabelText('Page parameter').textContent).toBe('none');
    });

    it('sorts all rows before splitting them into pages', async () => {
        // Arrange
        render(TableMemoryPagingTestHarness, { rows: createRows(12) });
        await goTo('next');

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Sort descending' }));

        // Assert
        expect(getPage()).toBe('Page 1 of 3');
        expect(getVisibleRows()).toBe('row-12,row-11,row-10,row-09,row-08');
    });

    it('opens the requested page once rows load and shows the last page when rows shrink', async () => {
        // Arrange
        const { rerender } = render(TableMemoryPagingTestHarness, { initialPage: 3, rows: [] });

        // Act
        await rerender({ rows: createRows(12) });

        // Assert
        expect(getPage()).toBe('Page 3 of 3');
        expect(getVisibleRows()).toBe('row-11,row-12');

        // Act
        await rerender({ rows: createRows(7) });

        // Assert
        expect(getPage()).toBe('Page 2 of 2');
        expect(getVisibleRows()).toBe('row-06,row-07');
    });
});

function createRows(count: number) {
    return Array.from({ length: count }, (_, index) => {
        const name = `row-${String(index + 1).padStart(2, '0')}`;
        return { id: name, name };
    });
}

function getPage(): null | string {
    return screen.getByLabelText(/^Page \d+ of \d+$/).getAttribute('aria-label');
}

function getVisibleRows(): null | string {
    return screen.getByLabelText('Visible rows').textContent;
}

async function goTo(page: 'first' | 'next'): Promise<void> {
    await fireEvent.click(screen.getByRole('button', { name: `Go to ${page} page` }));
}
