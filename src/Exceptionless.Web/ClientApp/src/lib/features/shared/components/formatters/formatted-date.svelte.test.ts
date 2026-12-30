import { cleanup, render } from '@testing-library/svelte';
import { flushSync } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { DateFormat } from '#shared/dates.ts';

import FormattedDate from './formatted-date.svelte';

const NOW = new Date(2026, 7, 11, 12, 0, 0);
const MINUTE = 60 * 1000;
const YEAR = 365 * 24 * 60 * MINUTE;

// Read only the visible text: the element also ends with the full date for screen readers.
function getVisibleText(container: HTMLElement): string | undefined {
    return container.querySelector('time')?.firstChild?.textContent?.trim();
}

describe('FormattedDate', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        vi.setSystemTime(NOW);
    });

    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it.each<{ age: number; expected: string; format: DateFormat | undefined; name: string }>([
        { age: 90 * MINUTE, expected: '2 hours ago', format: undefined, name: 'relative by default' },
        { age: 29 * MINUTE, expected: '29 minutes ago', format: 'auto', name: 'auto inside the window' },
        { age: 30 * MINUTE, expected: 'Aug 11, 11:30 AM', format: 'auto', name: 'auto at the end of the window' },
        { age: -5 * 1000, expected: 'in a few seconds', format: 'auto', name: 'auto ahead of a slow client clock' },
        { age: MINUTE, expected: 'Aug 11, 11:59 AM', format: 'date_time', name: 'date and time without the current year' },
        { age: YEAR, expected: 'Aug 11, 2025, 12:00 PM', format: 'date_time', name: 'date and time with an earlier year' },
        { age: MINUTE, expected: 'Aug 11, 2026, 11:59:00 AM', format: 'full', name: 'full' }
    ])('formats $name', ({ age, expected, format }) => {
        // Arrange
        const value = new Date(NOW.getTime() - age).toISOString();

        // Act
        const { container } = render(FormattedDate, { format, value });

        // Assert
        expect(getVisibleText(container)?.replace(/\s/g, ' ')).toBe(expected);
    });

    it('keeps the full timestamp in the title and screen reader text', () => {
        // Arrange
        const value = new Date(NOW.getTime() - 60 * MINUTE).toISOString();

        // Act
        const { container } = render(FormattedDate, { format: 'auto', value });

        // Assert
        const time = container.querySelector('time');
        expect(time?.title).toBe(new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'long' }));
        expect(time?.querySelector('.sr-only')?.textContent).toContain(time!.title);
    });

    it('switches auto to the date and time once the date leaves the window', () => {
        // Arrange
        const { container } = render(FormattedDate, { format: 'auto', value: new Date(NOW.getTime() - 29 * MINUTE).toISOString() });

        // Act
        vi.advanceTimersByTime(MINUTE);
        flushSync();

        // Assert
        expect(getVisibleText(container)).toMatch(/^Aug 11, 11:31/);
    });
});
