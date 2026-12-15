import { describe, expect, it } from 'vitest';

import { getBudgetThresholdEventCount, parseBudgetThresholds } from './budget-utils';
import { BudgetAlertCardSchema } from './schemas';

describe('organization budget controls', () => {
    it.each([
        ['80, 50, 80, 90', [50, 80, 90]],
        ['', []],
        ['  ,  ', []]
    ] as const)('normalizes threshold input %j', (input, expected) => {
        // Arrange
        const thresholds = input;

        // Act
        const result = parseBudgetThresholds(thresholds);

        // Assert
        expect(result).toEqual(expected);
    });

    it.each([
        [true, ''],
        [false, '50.5'],
        [false, '100']
    ] as const)('rejects invalid settings (%s, %j)', (enabled, thresholds) => {
        // Arrange
        const settings = { enabled, thresholds };

        // Act
        const result = BudgetAlertCardSchema.safeParse(settings);

        // Assert
        expect(result.success).toBe(false);
    });

    it.each([
        [1001, 50, 501],
        [-1, 50, null],
        [1001, 50.5, null]
    ] as const)('calculates the threshold for allowance %i at %s%%', (limit, threshold, expected) => {
        // Arrange
        const allowance = limit;

        // Act
        const result = getBudgetThresholdEventCount(allowance, threshold);

        // Assert
        expect(result).toBe(expected);
    });
});
