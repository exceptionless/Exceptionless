import { cleanup, render } from '@testing-library/svelte';
import { flushSync } from 'svelte';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import EventDateCell from './event-date-cell.svelte';

const NOW = new Date(2026, 7, 11, 12, 0, 0);
const MINUTE = 60 * 1000;

function renderEvent(age: number) {
    const { container } = render(EventDateCell, { value: new Date(NOW.getTime() - age).toISOString() });
    // Anchor assertions to the start of this text: it also ends with the full date for screen readers.
    return () => container.querySelector('time')?.textContent?.trim();
}

describe('EventDateCell', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        vi.setSystemTime(NOW);
    });

    afterEach(() => {
        cleanup();
        vi.useRealTimers();
    });

    it.each([
        { age: 29 * MINUTE, expected: /^29 minutes ago/, name: 'inside the window' },
        { age: 30 * MINUTE, expected: /^Aug 11, 2026, 11:30:00/, name: 'at the end of the window' },
        { age: -5 * 1000, expected: /^in a few seconds/, name: 'ahead of a slow client clock' }
    ])('formats an event $name', ({ age, expected }) => {
        // Arrange & Act
        const text = renderEvent(age);

        // Assert
        expect(text()).toMatch(expected);
    });

    it('keeps the full timestamp in the title and screen reader text of an older event', () => {
        // Arrange
        const value = new Date(NOW.getTime() - 60 * MINUTE).toISOString();

        // Act
        const { container } = render(EventDateCell, { value });

        // Assert
        const time = container.querySelector('time');
        expect(time?.title).toBe(new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'long' }));
        expect(time?.querySelector('.sr-only')?.textContent).toContain(time!.title);
    });

    it('switches to the date and time once the event leaves the window', () => {
        // Arrange
        const text = renderEvent(29 * MINUTE);

        // Act
        vi.advanceTimersByTime(MINUTE);
        flushSync();

        // Assert
        expect(text()).toMatch(/^Aug 11, 2026, 11:31:00/);
    });
});
