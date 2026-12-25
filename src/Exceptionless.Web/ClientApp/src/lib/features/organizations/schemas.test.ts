import { describe, expect, it } from 'vitest';

import { BudgetAlertSchema, parseBudgetAlertThresholds } from './schemas';

describe('parseBudgetAlertThresholds', () => {
    it.each([
        ['80, 50,80,, 90', [50, 80, 90]],
        [' , ', []]
    ])('reads %j', (input, expected) => {
        // Act
        const result = parseBudgetAlertThresholds(input);

        // Assert
        expect(result).toEqual(expected);
    });
});

describe('BudgetAlertSchema', () => {
    it.each([
        [true, '1, 99', true],
        [true, '10, 20, 30, 40, 50, 50', true],
        [true, '10, 20, 30, 40, 50, 60', false],
        [true, '', false],
        [false, '', true],
        [false, '0', false],
        [true, '100', false],
        [true, '50.5', false],
        [true, '50%', false]
    ])('validates enabled %j with thresholds %j', (enabled, thresholds, expected) => {
        // Act
        const result = BudgetAlertSchema.safeParse({ enabled, thresholds });

        // Assert
        expect(result.success).toBe(expected);
    });
});
