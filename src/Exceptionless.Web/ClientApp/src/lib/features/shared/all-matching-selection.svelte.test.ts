import { describe, expect, it, vi } from 'vitest';

import { createAllMatchingSelection, getAllMatchingIdentity } from './all-matching-selection.svelte';

describe('createAllMatchingSelection', () => {
    it('is active only for the query it was made for', () => {
        // Arrange
        const identity = getAllMatchingIdentity({ filter: 'type:error', organizationId: 'organization-id', time: '[now-7d TO now]' });
        const selection = createAllMatchingSelection(
            () => identity,
            async () => undefined
        );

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
        const selection = createAllMatchingSelection(
            () => identity,
            async () => undefined
        );
        selection.select(1234);

        // Act
        identity = getAllMatchingIdentity(changed);

        // Assert
        expect(selection.active).toBeUndefined();
    });

    it('ignores a count that was fetched for a filter that is no longer showing', () => {
        // Arrange
        let identity = getAllMatchingIdentity({ filter: 'type:error', organizationId: 'organization-id' });
        const refreshCount = vi.fn(async () => 1234);
        const selection = createAllMatchingSelection(() => identity, refreshCount);
        const identityWhenCountingStarted = selection.identity;

        // Act
        identity = getAllMatchingIdentity({ filter: 'type:log', organizationId: 'organization-id' });
        const selected = selection.select(1234, identityWhenCountingStarted);

        // Assert
        expect(selected).toBe(false);
        expect(refreshCount).not.toHaveBeenCalled();
        expect(selection.active).toBeUndefined();
    });

    it('does not come back when the original query is restored after being cleared', () => {
        // Arrange
        const original = getAllMatchingIdentity({ filter: 'type:error', organizationId: 'organization-id' });
        let identity = original;
        const selection = createAllMatchingSelection(
            () => identity,
            async () => undefined
        );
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
        const count = Promise.withResolvers<number | undefined>();
        const selection = createAllMatchingSelection(
            () => 'query',
            () => count.promise
        );

        // Act
        const selected = selection.select(5);
        const initialCount = selection.active?.count;
        count.resolve(7);
        await count.promise;

        // Assert
        expect(selected).toBe(true);
        expect(initialCount).toBe(5);
        expect(selection.active?.count).toBe(7);
    });

    it('does not restore a selection cleared while the count was loading', async () => {
        // Arrange
        const count = Promise.withResolvers<number | undefined>();
        const selection = createAllMatchingSelection(
            () => 'query',
            () => count.promise
        );
        selection.select(5);

        // Act
        selection.clear();
        count.resolve(7);
        await count.promise;

        // Assert
        expect(selection.active).toBeUndefined();
    });

    it('does not overwrite a newer selection when an earlier count finishes later', async () => {
        // Arrange
        const firstCount = Promise.withResolvers<number | undefined>();
        const secondCount = Promise.withResolvers<number | undefined>();
        const refreshCount = vi.fn<() => Promise<number | undefined>>().mockReturnValueOnce(firstCount.promise).mockReturnValueOnce(secondCount.promise);
        const selection = createAllMatchingSelection(() => 'query', refreshCount);
        selection.select(5);
        selection.select(6);

        // Act
        secondCount.resolve(8);
        await secondCount.promise;
        firstCount.resolve(7);
        await firstCount.promise;

        // Assert
        expect(selection.active?.count).toBe(8);
    });

    it('does not apply a refreshed count to a different query', async () => {
        // Arrange
        let identity = 'first';
        const count = Promise.withResolvers<number | undefined>();
        const selection = createAllMatchingSelection(
            () => identity,
            () => count.promise
        );
        selection.select(5);

        // Act
        identity = 'second';
        count.resolve(7);
        await count.promise;
        const activeForDifferentQuery = selection.active;
        identity = 'first';

        // Assert
        expect(activeForDifferentQuery).toBeUndefined();
        expect(selection.active?.count).toBe(5);
    });

    it('keeps the displayed estimate if the refresh fails', async () => {
        // Arrange
        const count = Promise.withResolvers<number>();
        const selection = createAllMatchingSelection(
            () => 'query',
            () => count.promise
        );

        // Act
        selection.select(5);
        count.reject(new Error('Count unavailable'));
        await count.promise.catch(() => undefined);

        // Assert
        expect(selection.active?.count).toBe(5);
    });

    it('keeps the selection when only the form of the query changed', () => {
        // Arrange
        let identity = 'tag:a reference:b';
        const selection = createAllMatchingSelection(
            () => identity,
            () => new Promise<undefined>(() => {})
        );
        selection.select(5);
        const previousIdentity = selection.identity;

        // Act
        identity = 'reference:b tag:a';
        selection.keep(previousIdentity);

        // Assert
        expect(selection.active?.count).toBe(5);
    });

    it('does not keep a selection made for a different query', () => {
        // Arrange
        let identity = 'first';
        const selection = createAllMatchingSelection(
            () => identity,
            () => new Promise<undefined>(() => {})
        );
        selection.select(5);

        // Act
        identity = 'second';
        selection.keep('other');

        // Assert
        expect(selection.active).toBeUndefined();
    });
});
