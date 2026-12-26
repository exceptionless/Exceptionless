import { describe, expect, it } from 'vitest';

import type { RateNotification } from '#features/projects/models.ts';

import { addOrReplaceRateNotification, formatMinutes } from '#features/projects/rate-notifications.ts';
import { RateNotificationEvents } from '#generated/api.ts';

const errors: RateNotification = { cooldown_minutes: 60, events: RateNotificationEvents.Errors, threshold: 1000, window_minutes: 5 };
const events: RateNotification = { ...errors, events: RateNotificationEvents.All, threshold: 1, window_minutes: 30 };

describe('formatMinutes', () => {
    it('formats minutes in the largest whole unit', () => {
        // Arrange
        const minutes = [60, 90, 240, 1440];

        // Act
        const formatted = minutes.map(formatMinutes);

        // Assert
        expect(formatted).toEqual(['1 hour', '90 minutes', '4 hours', '1 day']);
    });
});

describe('addOrReplaceRateNotification', () => {
    it.each([
        { changes: { threshold: 50 }, expected: [errors, events, { ...errors, threshold: 50 }], name: 'adds a new rule' },
        { changes: { cooldown_minutes: 240 }, expected: [events, { ...errors, cooldown_minutes: 240 }], name: 'replaces a rule that counts the same thing' },
        { changes: { threshold: 50 }, editing: errors, expected: [{ ...errors, threshold: 50 }, events], name: 'keeps the position of an edited rule' },
        { changes: events, editing: errors, expected: [events], name: 'merges an edited rule into the rule it now matches' },
        {
            changes: { threshold: 50 },
            editing: { ...errors, threshold: 10 },
            expected: [errors, events, { ...errors, threshold: 50 }],
            name: 'adds an edited rule that was removed in another tab'
        }
    ])('$name', ({ changes, editing, expected }) => {
        // Arrange: the rules are new objects after each refresh.
        const rules = [{ ...errors }, { ...events }];
        const rule = { ...errors, ...changes };

        // Act
        const result = addOrReplaceRateNotification(rules, rule, editing);

        // Assert
        expect(result).toEqual(expected);
    });
});
