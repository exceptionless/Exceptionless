import { describe, expect, it } from 'vitest';

import { DateFilter, ProjectFilter, StatusFilter } from '#features/events/components/filters/models.svelte.ts';

import { moveFilter } from './filter-order';

describe('moveFilter', () => {
    it('moves a filter before another one', () => {
        // Arrange
        const project = new ProjectFilter();
        const date = new DateFilter('date', '[now-7d TO now]');
        const status = new StatusFilter();

        // Act
        const result = moveFilter([project, date, status], status.id, project.id, 'before');

        // Assert
        expect(result).toEqual([status, project, date]);
    });

    it('moves a filter past a hidden one without disturbing it', () => {
        // Arrange
        const project = new ProjectFilter();
        const hidden = new StatusFilter();
        hidden.hidden = true;
        const date = new DateFilter('date', '[now-7d TO now]');

        // Act
        const result = moveFilter([project, hidden, date], project.id, date.id, 'after');

        // Assert
        expect(result).toEqual([hidden, date, project]);
    });

    it('returns the same array when nothing moves', () => {
        // Arrange
        const project = new ProjectFilter();
        const date = new DateFilter('date', '[now-7d TO now]');
        const filters = [project, date];

        // Act
        const result = moveFilter(filters, project.id, date.id, 'before');

        // Assert
        expect(result).toBe(filters);
    });
});
