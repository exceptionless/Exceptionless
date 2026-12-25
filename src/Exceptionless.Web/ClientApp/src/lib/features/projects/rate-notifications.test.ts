import { describe, expect, it } from 'vitest';

import type { RateNotification } from './models';

import { RateNotificationEvents } from '../../generated/api';
import { addOrReplaceRateNotification, describeRateNotification, formatMinutes } from './rate-notifications';

const errors: RateNotification = { cooldown_minutes: 60, events: RateNotificationEvents.Errors, threshold: 1000, window_minutes: 5 };
const events: RateNotification = { ...errors, events: RateNotificationEvents.All, threshold: 1, window_minutes: 30 };

describe('describeRateNotification', () => {
    it.each([
        { expected: '1,000 errors in 5 minutes', rule: errors },
        { expected: '1 event in 30 minutes', rule: events }
    ])('describes "$expected"', ({ expected, rule }) => {
        // Act
        const description = describeRateNotification(rule);

        // Assert
        expect(description).toBe(expected);
    });
});

describe('formatMinutes', () => {
    it.each([
        [60, '1 hour'],
        [90, '90 minutes'],
        [240, '4 hours'],
        [1440, '1 day']
    ])('formats %i minutes in the largest whole unit', (minutes, expected) => {
        // Act
        const formatted = formatMinutes(minutes);

        // Assert
        expect(formatted).toBe(expected);
    });
});

describe('addOrReplaceRateNotification', () => {
    it.each([
        { editing: undefined, expected: [errors, events], name: 'adds a new rule', rule: events, rules: [errors] },
        {
            editing: undefined,
            expected: [{ ...errors, cooldown_minutes: 240 }],
            name: 'replaces a rule that counts the same thing',
            rule: { ...errors, cooldown_minutes: 240 },
            rules: [errors]
        },
        {
            editing: errors,
            expected: [{ ...errors, threshold: 50 }, events],
            name: 'keeps the position of an edited rule',
            rule: { ...errors, threshold: 50 },
            rules: [errors, events]
        },
        { editing: errors, expected: [events], name: 'merges an edited rule into the rule it now matches', rule: { ...events }, rules: [errors, events] }
    ])('$name', ({ editing, expected, rule, rules }) => {
        // Act
        const result = addOrReplaceRateNotification(rules, rule, editing);

        // Assert
        expect(result).toEqual(expected);
    });
});
