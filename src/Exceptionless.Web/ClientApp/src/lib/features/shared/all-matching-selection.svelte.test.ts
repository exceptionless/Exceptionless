import { describe, expect, it } from 'vitest';

import { createAllMatchingSelection, getAllMatchingIdentity } from './all-matching-selection.svelte';

describe('createAllMatchingSelection', () => {
    it('is active only for the query it was made for', () => {
        // Arrange
        const identity = getAllMatchingIdentity({ filter: 'type:error', organizationId: 'organization-id', time: '[now-7d TO now]' });
        const selection = createAllMatchingSelection(() => identity);

        // Act
        selection.select(1234);

        // Assert
        expect(selection.active).toEqual({ count: 1234, identity });
    });

    it.each([
        ['filter', { filter: 'type:log', organizationId: 'organization-id', time: '[now-7d TO now]' }],
        ['time range', { filter: 'type:error', organizationId: 'organization-id', time: '[now-30d TO now]' }],
        ['project filter', { filter: 'type:error project:project-b', organizationId: 'organization-id', time: '[now-7d TO now]' }],
        ['saved view', { filter: 'type:error', organizationId: 'organization-id', savedViewId: 'view-2', time: '[now-7d TO now]' }],
        ['organization', { filter: 'type:error', organizationId: 'another-organization', time: '[now-7d TO now]' }]
    ])('is dropped when the %s changes', (_, changed) => {
        // Arrange
        let identity = getAllMatchingIdentity({ filter: 'type:error', organizationId: 'organization-id', time: '[now-7d TO now]' });
        const selection = createAllMatchingSelection(() => identity);
        selection.select(1234);

        // Act
        identity = getAllMatchingIdentity(changed);

        // Assert
        expect(selection.active).toBeUndefined();
    });

    it('ignores a count that was fetched for a filter that is no longer showing', () => {
        // Arrange
        let identity = getAllMatchingIdentity({ filter: 'type:error', organizationId: 'organization-id' });
        const selection = createAllMatchingSelection(() => identity);
        const identityWhenCountingStarted = selection.identity;

        // Act
        identity = getAllMatchingIdentity({ filter: 'type:log', organizationId: 'organization-id' });
        const selected = selection.select(1234, identityWhenCountingStarted);

        // Assert
        expect(selected).toBe(false);
        expect(selection.active).toBeUndefined();
    });

    it('does not come back when the original query is restored after being cleared', () => {
        // Arrange
        const original = getAllMatchingIdentity({ filter: 'type:error', organizationId: 'organization-id' });
        let identity = original;
        const selection = createAllMatchingSelection(() => identity);
        selection.select(10);

        // Act
        identity = getAllMatchingIdentity({ filter: 'type:log', organizationId: 'organization-id' });
        selection.clear();
        identity = original;

        // Assert
        expect(selection.active).toBeUndefined();
    });

    it('selects the displayed estimate immediately and updates it when the count finishes', async () => {
        // Arrange
        const selection = createAllMatchingSelection(() => 'query');
        const count = Promise.withResolvers<number | undefined>();

        // Act
        selection.select(5);
        const pending = selection.refreshCount(() => count.promise);
        const initialCount = selection.active?.count;
        count.resolve(7);
        await pending;

        // Assert
        expect(initialCount).toBe(5);
        expect(selection.active?.count).toBe(7);
    });

    it('does not restore a selection cleared while the count was loading', async () => {
        // Arrange
        const selection = createAllMatchingSelection(() => 'query');
        const count = Promise.withResolvers<number | undefined>();
        selection.select(5);
        const pending = selection.refreshCount(() => count.promise);

        // Act
        selection.clear();
        count.resolve(7);
        await pending;

        // Assert
        expect(selection.active).toBeUndefined();
    });

    it('does not overwrite a newer selection when an earlier count finishes later', async () => {
        // Arrange
        const selection = createAllMatchingSelection(() => 'query');
        const firstCount = Promise.withResolvers<number | undefined>();
        const secondCount = Promise.withResolvers<number | undefined>();
        selection.select(5);
        const first = selection.refreshCount(() => firstCount.promise);
        selection.select(6);
        const second = selection.refreshCount(() => secondCount.promise);

        // Act
        secondCount.resolve(8);
        await second;
        firstCount.resolve(7);
        await first;

        // Assert
        expect(selection.active?.count).toBe(8);
    });

    it('does not apply a refreshed count to a different query', async () => {
        // Arrange
        let identity = 'first';
        const selection = createAllMatchingSelection(() => identity);
        const count = Promise.withResolvers<number | undefined>();
        selection.select(5);
        const pending = selection.refreshCount(() => count.promise);

        // Act
        identity = 'second';
        count.resolve(7);
        await pending;
        const activeForDifferentQuery = selection.active;
        identity = 'first';

        // Assert
        expect(activeForDifferentQuery).toBeUndefined();
        expect(selection.active?.count).toBe(5);
    });
});
