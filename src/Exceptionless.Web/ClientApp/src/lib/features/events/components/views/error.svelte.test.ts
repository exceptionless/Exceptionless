import { render, screen } from '@testing-library/svelte';
import { describe, expect, it, vi } from 'vitest';

import type { PersistentEvent } from '../../models';
import type { ModuleInfo } from '../../models/event-data';

import ErrorView from './error.svelte';

vi.mock('#features/events/components/filters/index.ts', () => ({ StringTrigger: null, VersionTrigger: null }));

function createErrorEvent(modules: unknown): PersistentEvent {
    return {
        created_utc: '2026-01-01T00:00:00Z',
        data: {
            '@error': {
                modules: modules as ModuleInfo[],
                type: 'InvalidOperationException'
            }
        },
        date: '2026-01-01T00:00:00Z',
        id: 'event-id',
        is_first_occurrence: false,
        organization_id: 'organization-id',
        project_id: 'project-id',
        stack_id: 'stack-id',
        type: 'error'
    };
}

describe('Error view', () => {
    it('lists the modules reported with the error', () => {
        // Arrange
        const event = createErrorEvent([{ name: 'Example.App', version: '1.0.0' }]);

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('cell', { name: 'Example.App' })).toBeVisible();
    });

    it.each([
        ['has an empty entry', [null, { name: 'Example.App' }]],
        ['is an object', { 0: { name: 'Example.App' }, length: 1 }]
    ])('shows the error when the module list %s', (_case, modules) => {
        // Arrange
        const event = createErrorEvent(modules);

        // Act
        render(ErrorView, { event, filterChanged: vi.fn() });

        // Assert
        expect(screen.getByRole('cell', { name: 'InvalidOperationException' })).toBeVisible();
    });
});
