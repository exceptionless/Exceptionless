import { describe, expect, it } from 'vitest';

import { BudgetAlertSchema, parseBudgetAlertThresholds } from './schemas';

describe('parseBudgetAlertThresholds', () => {
    it('returns sorted, unique numbers', () => {
        // Arrange
        const value = '80, 50,80,, 90';

        // Act
        const thresholds = parseBudgetAlertThresholds(value);

        // Assert
        expect(thresholds).toEqual([50, 80, 90]);
    });
});

describe('BudgetAlertSchema', () => {
    it.each([
        ['1, 25, 50, 75, 99', true],
        ['', true],
        ['0', false],
        ['100', false],
        ['50.5', false],
        ['50%', false],
        ['10, 20, 30, 40, 50, 60', false]
    ])('validates %j', (thresholds, expected) => {
        // Arrange
        const formData = { thresholds };

        // Act
        const result = BudgetAlertSchema.safeParse(formData);

        // Assert
        expect(result.success).toBe(expected);
    });
});
