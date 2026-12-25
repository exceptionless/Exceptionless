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
        ['1, 99', true],
        ['', false],
        ['0', false],
        ['100', false],
        ['50.5', false],
        ['50%', false]
    ])('validates thresholds %j', (thresholds, expected) => {
        // Act
        const result = BudgetAlertSchema.safeParse({ enabled: true, thresholds });

        // Assert
        expect(result.success).toBe(expected);
    });
});
