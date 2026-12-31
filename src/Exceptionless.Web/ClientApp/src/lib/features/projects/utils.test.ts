import { describe, expect, it } from 'vitest';

import type { ViewOrganization } from '#features/organizations/models.ts';

import type { ViewProject } from './models.ts';

import { getRemainingProjectEventLimit } from './utils.ts';

describe('getRemainingProjectEventLimit', () => {
    it.each([
        { expected: 900, limit: null, organizationLimit: 1000, reason: 'the organization has 900 left and the project has no limit', total: 60 },
        { expected: 40, limit: 100, organizationLimit: 1000, reason: 'the project has 40 left', total: 60 },
        { expected: 0, limit: 50, organizationLimit: 1000, reason: 'the project is over a lowered limit', total: 60 },
        { expected: 900, limit: 5000, organizationLimit: 1000, reason: 'the organization has less left than the project', total: 60 },
        { expected: 190, limit: null, organizationLimit: 1000, percent: 25, reason: 'the project has 190 left of its percentage', total: 60 },
        { expected: 40, limit: 100, organizationLimit: -1, reason: 'the project has 40 left and the organization is unlimited', total: 60 }
    ])('returns $expected when $reason', ({ expected, limit, organizationLimit, percent, total }) => {
        // Arrange
        const utcNow = new Date().toISOString();
        const organization = { max_events_per_month: organizationLimit, usage: [{ date: utcNow, limit: organizationLimit, total: 100 }] } as ViewOrganization;
        const projectLimit = percent ? (organizationLimit * percent) / 100 : (limit ?? organizationLimit);
        const usageLimit = organizationLimit === -1 ? projectLimit : Math.min(projectLimit, organizationLimit);
        const project = { max_events_per_month: limit, max_events_percent: percent, usage: [{ date: utcNow, limit: usageLimit, total }] } as ViewProject;

        // Act
        const remaining = getRemainingProjectEventLimit(project, organization);

        // Assert
        expect(remaining).toBe(expected);
    });
});
