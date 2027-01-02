import { describe, expect, it } from 'vitest';

import { getMessagePattern } from './message-pattern.ts';

describe('getMessagePattern', () => {
    it.each([
        [['User alice signed in', 'User bob signed in'], 'User * signed in'],
        [['User alice signed in', 'User bob signed in', 'User carol signed in'], 'User * signed in'],
        [['Import of 5 items for acme done', 'Import of 9 items for globex done'], 'Import of * items for * done'],
        [['Moved a b to archive folder', 'Moved c d to archive folder'], 'Moved * to archive folder']
    ])('finds what %j have in common', (messages, expected) => {
        // Act
        const pattern = getMessagePattern(messages.map((title) => ({ title, type: 'log' })));

        // Assert
        expect(pattern).toBe(expected);
    });

    it.each([
        [['User alice signed in']],
        [['User alice signed in', 'User alice signed in']],
        [['User alice signed in', 'User bob signed in from Berlin']],
        [['Order accepted', 'Order rejected']],
        [['alice bob carol done', 'dave erin frank done']]
    ])('finds nothing in %j', (messages) => {
        // Act
        const pattern = getMessagePattern(messages.map((title) => ({ title, type: 'log' })));

        // Assert
        expect(pattern).toBeUndefined();
    });

    it('leaves errors alone, since their message is only part of what makes them the same', () => {
        // Arrange
        const errors = ['User alice signed in', 'User bob signed in'].map((title) => ({ title, type: 'error' }));

        // Act
        const pattern = getMessagePattern(errors);

        // Assert
        expect(pattern).toBeUndefined();
    });
});
