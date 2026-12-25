import { describe, expect, it } from 'vitest';

import type { ViewOrganization } from '#features/organizations/models.ts';

import type { ViewProject } from './models.ts';

import { getRemainingProjectEventLimit } from './utils.ts';

describe('getRemainingProjectEventLimit', () => {
    it.each([
        { expected: 900, limit: null, reason: 'the organization has 900 left and the project has no limit', total: 60 },
        { expected: 40, limit: 100, reason: 'the project has 40 left', total: 60 },
        { expected: 0, limit: 50, reason: 'the project is over a lowered limit', total: 60 },
        { expected: 900, limit: 5000, reason: 'the organization has less left than the project', total: 60 }
    ])('returns $expected when $reason', ({ expected, limit, total }) => {
        // Arrange
        const date = new Date().toISOString();
        const organization = { max_events_per_month: 1000, usage: [{ date, limit: 1000, total: 100 }] } as ViewOrganization;
        const project = { max_events_per_month: limit, usage: [{ date, total }] } as ViewProject;

        // Act
        const remaining = getRemainingProjectEventLimit(project, organization);

        // Assert
        expect(remaining).toBe(expected);
    });
});
