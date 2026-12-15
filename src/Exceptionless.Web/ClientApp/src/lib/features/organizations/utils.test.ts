import { describe, expect, it } from 'vitest';

import type { ViewOrganization } from './models';

import { getEffectiveEventLimit, getMonthlyEventUsage, getUtcMonthKey, isApproachingMonthlyEventLimit } from './utils';

function organization(overrides: Partial<ViewOrganization>): ViewOrganization {
    return { bonus_events_per_month: 0, max_events_per_month: 1000, usage: [], ...overrides } as ViewOrganization;
}

describe('getEffectiveEventLimit', () => {
    it('uses the current usage limit so active bonus events match backend enforcement', () => {
        // Arrange
        const now = new Date();
        const usageDate = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), 1));
        const value = organization({
            bonus_events_per_month: 250,
            max_events_per_month: 1000,
            usage: [{ blocked: 0, date: usageDate.toISOString(), deleted: 0, discarded: 0, limit: 1250, too_big: 0, total: 0 }]
        });

        // Act
        const limit = getEffectiveEventLimit(value);

        // Assert
        expect(limit).toBe(1250);
    });

    it('preserves unlimited organizations', () => {
        // Arrange
        const value = organization({ max_events_per_month: -1 });

        // Act
        const limit = getEffectiveEventLimit(value);

        // Assert
        expect(limit).toBe(-1);
    });

    it('treats legacy zero-limit organizations as unlimited', () => {
        // Arrange
        const value = organization({ max_events_per_month: 0 });

        // Act
        const limit = getEffectiveEventLimit(value);

        // Assert
        expect(limit).toBe(-1);
    });
});

describe('getUtcMonthKey', () => {
    it('changes only when the UTC month changes', () => {
        expect(getUtcMonthKey(new Date('2026-08-01T00:00:00.000Z'))).toBe(getUtcMonthKey(new Date('2026-08-31T23:59:59.999Z')));
        expect(getUtcMonthKey(new Date('2026-09-01T00:00:00.000Z'))).not.toBe(getUtcMonthKey(new Date('2026-08-31T23:59:59.999Z')));
    });
});

describe('getMonthlyEventUsage', () => {
    const now = new Date('2026-10-22T12:00:00Z');

    function organizationWithUsage(usage: Partial<ViewOrganization['usage'][number]>[]): ViewOrganization {
        return {
            usage: usage.map((entry) => ({ blocked: 0, date: '2026-10-01T00:00:00Z', deleted: 0, discarded: 0, limit: 3000, too_big: 0, total: 0, ...entry }))
        } as ViewOrganization;
    }

    it('returns the current month usage against the limit', () => {
        // Arrange
        const organization = organizationWithUsage([{ total: 2400 }]);

        // Act
        const usage = getMonthlyEventUsage(organization, now);

        // Assert
        expect(usage).toEqual({ limit: 3000, percent: 0.8, total: 2400 });
    });

    it('ignores usage from an earlier month', () => {
        // Arrange
        const organization = organizationWithUsage([{ date: '2026-09-01T00:00:00Z', total: 2900 }]);

        // Act
        const usage = getMonthlyEventUsage(organization, now);

        // Assert
        expect(usage).toBeUndefined();
    });

    it('ignores unlimited plans', () => {
        // Arrange
        const organization = organizationWithUsage([{ limit: -1, total: 2900 }]);

        // Act
        const usage = getMonthlyEventUsage(organization, now);

        // Assert
        expect(usage).toBeUndefined();
    });

    it.each([
        [2399, false],
        [2400, true],
        [3000, true]
    ])('warns at 80%% of the limit (%i of 3000 events: %s)', (total, expected) => {
        // Arrange
        const organization = organizationWithUsage([{ total }]);

        // Act
        const approachingLimit = isApproachingMonthlyEventLimit(organization, now);

        // Assert
        expect(approachingLimit).toBe(expected);
    });
});
