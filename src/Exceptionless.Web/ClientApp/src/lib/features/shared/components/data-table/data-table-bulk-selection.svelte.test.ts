import { cleanup, fireEvent, render, screen } from '@testing-library/svelte';
import { afterEach, describe, expect, it, vi } from 'vitest';

import BulkSelection from './data-table-bulk-selection.svelte';

const baseProps = {
    isPageSelected: false,
    noun: 'event',
    onClear: vi.fn(),
    onSelectAllMatching: vi.fn(),
    pageCount: 20,
    selectedCount: 0
};

function statusText(): string {
    return (screen.getByRole('status').textContent ?? '').replace(/\s+/g, ' ').trim();
}

describe('DataTableBulkSelection', () => {
    afterEach(cleanup);

    it('counts the selected rows and offers to clear them', async () => {
        // Arrange
        const onClear = vi.fn();
        render(BulkSelection, { props: { ...baseProps, onClear, selectedCount: 3, totalMatching: 1234 } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Clear selection' }));

        // Assert
        expect(statusText()).toMatch(/^3 selected\b/);
        expect(screen.queryByRole('button', { name: /Select all/ })).toBeNull();
        expect(onClear).toHaveBeenCalledOnce();
    });

    it('offers to select an approximate count of everything matching once the page is selected', async () => {
        // Arrange
        const onSelectAllMatching = vi.fn();
        render(BulkSelection, { props: { ...baseProps, isPageSelected: true, onSelectAllMatching, selectedCount: 20, totalMatching: 1234 } });

        // Act
        await fireEvent.click(screen.getByRole('button', { name: 'Select all ~1,234 events matching this filter' }));

        // Assert
        expect(statusText()).toMatch(/^20 selected · /);
        expect(onSelectAllMatching).toHaveBeenCalledOnce();
    });

    it('names everything matching the filter instead of the page count once it is selected', async () => {
        // Arrange
        const onClear = vi.fn();
        render(BulkSelection, { props: { ...baseProps, allMatchingCount: 1234, isPageSelected: true, onClear, selectedCount: 20, totalMatching: 1234 } });

        // Act
        await fireEvent.click(screen.getAllByRole('button', { name: 'Clear selection' })[0]!);

        // Assert
        expect(statusText()).toMatch(/^All ~1,234 events matching this filter selected · Clear selection/);
        expect(statusText()).not.toContain('20 selected');
        expect(screen.queryByRole('button', { name: /Select all/ })).toBeNull();
        expect(onClear).toHaveBeenCalledOnce();
    });

    it('names the items it was given', () => {
        // Arrange
        render(BulkSelection, { props: { ...baseProps, allMatchingCount: 1, isPageSelected: true, noun: 'stack', pageCount: 1, selectedCount: 1 } });

        // Act
        const text = statusText();

        // Assert
        expect(text).toMatch(/^All ~1 stack matching this filter selected/);
    });

    it.each([
        ['only some rows are selected', { isPageSelected: false, selectedCount: 5, totalMatching: 1234 }],
        ['the page already shows every match', { isPageSelected: true, selectedCount: 20, totalMatching: 20 }],
        ['the total is not known yet', { isPageSelected: true, selectedCount: 20, totalMatching: undefined }]
    ])('does not offer to select everything when %s', (_, props) => {
        // Arrange
        render(BulkSelection, { props: { ...baseProps, ...props } });

        // Act
        const offer = screen.queryByRole('button', { name: /Select all/ });

        // Assert
        expect(offer).toBeNull();
    });

    it('shows nothing when no rows are selected', () => {
        // Arrange
        render(BulkSelection, { props: { ...baseProps, totalMatching: 1234 } });

        // Act
        const text = statusText();

        // Assert
        expect(text).toBe('');
        expect(screen.queryByRole('button')).toBeNull();
    });
});
